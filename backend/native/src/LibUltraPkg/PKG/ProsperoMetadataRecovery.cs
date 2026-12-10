// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using LibUltraPkg.Content;

namespace LibUltraPkg.PKG;

public static class ProsperoMetadataRecovery
{
	private sealed record Record(uint Id, uint Flags, long Offset, int Size, string? Name);

	private sealed record Download(Uri Uri, long? Size, string? Sha256);

	private sealed class CertificateHandler(X509Certificate2 root) : HttpClientHandler
	{
		protected override void Dispose(bool disposing)
		{
			base.Dispose(disposing);
			if (disposing)
			{
				root.Dispose();
			}
		}
	}

	private static readonly Dictionary<uint, string> Names = new Dictionary<uint, string>
	{
		[1026u] = "nptitle.dat",
		[1027u] = "npbind.dat",
		[4097u] = "playgo-chunk.dat",
		[4100u] = "pronunciation.xml",
		[4101u] = "pronunciation.sig",
		[4102u] = "pic1.png",
		[4107u] = "shareparam.json",
		[4108u] = "shareoverlayimage.png",
		[4109u] = "save_data.png",
		[4110u] = "shareprivacyguardimage.png",
		[4608u] = "icon0.png",
		[4640u] = "pic0.png",
		[4672u] = "snd0.at9",
		[4704u] = "changeinfo/changeinfo.xml",
		[4736u] = "icon0.dds",
		[4768u] = "pic0.dds",
		[4800u] = "pic1.dds",
		[5248u] = "trophy2/trophy00.ucp",
		[5280u] = "uds/uds00.ucp",
		[8192u] = "param.json",
		[8208u] = "playgo-hash-table.dat",
		[8209u] = "playgo-ficm.dat",
		[8224u] = "uds/npbind.dat",
		[8225u] = "trophy2/npbind.dat",
		[8256u] = "pic2.png",
		[8288u] = "pic2.dds",
		[12288u] = "playgo-scenario.json"
	};

	public static HttpClient CreateHttpClient(string? certificatePath = null)
	{
		bool custom = !string.IsNullOrWhiteSpace(certificatePath);
		X509Certificate2 root;
		if (custom)
		{
			byte[] array = File.ReadAllBytes(certificatePath);
			root = (array.AsSpan().StartsWith("-----BEGIN CERTIFICATE-----"u8) ? X509Certificate2.CreateFromPem(Encoding.ASCII.GetString(array)) : X509CertificateLoader.LoadCertificate(array));
		}
		else
		{
			using Stream stream = typeof(ProsperoMetadataRecovery).Assembly.GetManifestResourceStream("LibUltraPkg.PKG.SonyMetadataRoot05.pem") ?? throw new InvalidOperationException("Sony metadata CA resource is missing.");
			using StreamReader streamReader = new StreamReader(stream, Encoding.ASCII);
			root = X509Certificate2.CreateFromPem(streamReader.ReadToEnd());
			if (!root.GetCertHashString(HashAlgorithmName.SHA256).Equals("51D5A7833F67F1D1C6212F75997E4B83DADA0F7910BA4B5A3FA4E9B7B9BC827C", StringComparison.Ordinal))
			{
				throw new InvalidDataException("Unexpected Sony metadata CA fingerprint.");
			}
		}
		return new HttpClient(new CertificateHandler(root)
		{
			AllowAutoRedirect = false,
			ServerCertificateCustomValidationCallback = (HttpRequestMessage request, X509Certificate2? certificate, X509Chain? _, SslPolicyErrors errors) =>
			{
				if (errors == SslPolicyErrors.None)
				{
					return true;
				}
				if (certificate == null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != 0)
				{
					return false;
				}
				if (!custom && request.RequestUri?.DnsSafeHost != "sgst.prod.dl.playstation.net")
				{
					return false;
				}
				using X509Chain x509Chain = new X509Chain();
				x509Chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
				x509Chain.ChainPolicy.CustomTrustStore.Add(root);
				x509Chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
				x509Chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
				return x509Chain.Build(certificate);
			}
		})
		{
			Timeout = TimeSpan.FromMinutes(30L)
		};
	}

	public static async Task<ProsperoMetadataRecoveryResult> RecoverAsync(ProsperoMetadataRecoveryOptions options, Action<string>? log = null, CancellationToken cancellationToken = default(CancellationToken), HttpClient? httpClient = null)
	{
		ArgumentNullException.ThrowIfNull(options, "options");
		ArgumentException.ThrowIfNullOrWhiteSpace(options.SourceFolder, "options.SourceFolder");
		string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.SourceFolder));
		if (!Directory.Exists(source) || Path.GetDirectoryName(source) == null)
		{
			throw new DirectoryNotFoundException("Select an existing game source folder.");
		}
		long maximumPackageBytes = options.MaximumPackageBytes;
		if ((maximumPackageBytes < 4096 || maximumPackageBytes > 2147483648u) ? true : false)
		{
			throw new ArgumentOutOfRangeException("MaximumPackageBytes");
		}
		RejectLinks(source, Path.Combine(source, "sce_sys", "param.json"));
		byte[] localParamBytes = await File.ReadAllBytesAsync(Path.Combine(source, "sce_sys", "param.json"), cancellationToken);
		JsonObject local = (JsonNode.Parse(JsonBytes(localParamBytes).Span) as JsonObject) ?? throw new InvalidDataException("The source param.json must be a JSON object.");
		string contentId = Required(local, "contentId");
		string version = Required(local, "contentVersion");
		Uri url = HttpUri(string.IsNullOrWhiteSpace(options.SourceUrl) ? Required(local, "versionFileUri").Trim() : options.SourceUrl.Trim());
		using HttpClient owned = ((httpClient == null) ? CreateHttpClient(options.CertificatePath) : null);
		HttpClient client = httpClient ?? owned;
		log?.Invoke($"Looking for {contentId}, version {version}.");
		Download download = await ResolveDownloadAsync(client, url, contentId, version, cancellationToken);
		long? size = download.Size;
		if (size.HasValue)
		{
			long valueOrDefault = size.GetValueOrDefault();
			if (valueOrDefault <= 0 || valueOrDefault > options.MaximumPackageBytes)
			{
				throw new InvalidDataException($"Metadata piece is too large: {valueOrDefault:N0} bytes.");
			}
		}
		string backup = Path.Combine(Path.GetDirectoryName(source), Path.GetFileName(source) + ".metadata-backups", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
		RejectLinks(Path.GetDirectoryName(source), backup);
		Directory.CreateDirectory(backup);
		string package = Path.Combine(backup, "source_sc.pkg");
		string stage = Path.Combine(backup, "staged");
		string originals = Path.Combine(backup, "originals");
		List<string> restored = new List<string>();
		List<string> skipped = new List<string>();
		List<(string Relative, string Stage, string Target, string? Original)> changes = new List<(string, string, string, string)>();
		List<(string Target, string? Original)> applied = new List<(string, string)>();
		try
		{
			log?.Invoke("Downloading metadata piece only: " + download.Uri);
			string hash = await DownloadPackageAsync(client, download, package, options.MaximumPackageBytes, log, cancellationToken);
			using (FileStream input = File.OpenRead(package))
			{
				if (!FilesEqual(Path.Combine(source, "sce_sys", "param.json"), localParamBytes))
				{
					throw new IOException("Source param.json changed while metadata was being downloaded.");
				}
				List<Record> list = ReadRecords(input, contentId);
				Record record = list.SingleOrDefault((Record r) => r.Id == 8192) ?? throw new InvalidDataException("Metadata package has no param.json record.");
				if ((record.Flags & 0x80000000u) != 0)
				{
					throw new InvalidDataException("The package param.json is protected; it cannot be used to verify the source version.");
				}
				byte[] paramBytes = ReadRecord(input, record, 4194304);
				JsonObject jsonObject = (JsonNode.Parse(JsonBytes(paramBytes).Span) as JsonObject) ?? throw new InvalidDataException("Downloaded param.json is not a JSON object.");
				if (Required(jsonObject, "contentId") != contentId || Required(jsonObject, "contentVersion") != version)
				{
					throw new InvalidDataException("Downloaded metadata does not match the dump contentId/contentVersion. Source files were not changed.");
				}
				JsonNode jsonNode = local["titleId"];
				if (jsonNode != null && jsonObject["titleId"]?.GetValue<string>() != jsonNode.GetValue<string>())
				{
					throw new InvalidDataException("Downloaded metadata has a different titleId.");
				}
				if (!options.RestoreOriginalRuntimeSettings)
				{
					string[] array = new string[3] { "sdkVersion", "requiredSystemSoftwareVersion", "applicationDrmType" };
					foreach (string propertyName in array)
					{
						JsonNode jsonNode2 = local[propertyName];
						if (jsonNode2 != null)
						{
							jsonObject[propertyName] = jsonNode2.DeepClone();
						}
					}
					paramBytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(jsonObject.ToJsonString(new JsonSerializerOptions
					{
						WriteIndented = true,
						Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
					}) + "\r\n");
				}
				HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				foreach (Record record2 in list)
				{
					cancellationToken.ThrowIfCancellationRequested();
					string name = RecoveryName(record2);
					if (name == null || record2.Size == 0)
					{
						continue;
					}
					if (!seen.Add(name))
					{
						throw new InvalidDataException("Duplicate metadata destination: " + name);
					}
					string relative = "sce_sys/" + name;
					if (IsProtectedRecord(record2))
					{
						string existing = SafePath(source, relative);
						RejectLinks(source, existing);
						if (name.EndsWith(".ucp", StringComparison.OrdinalIgnoreCase) && File.Exists(existing))
						{
							if (new FileInfo(existing).Length > 134217728)
							{
								throw new InvalidDataException("Existing protected UCP exceeds the validation limit: " + existing);
							}
							if (!ProsperoUcp.Validate(await File.ReadAllBytesAsync(existing, cancellationToken), out string error))
							{
								throw new InvalidDataException("Downloaded UCP is sealed and cannot replace the invalid local file " + existing + ": " + error + " Restore a verified original from .metadata-backups or obtain a decrypted dump copy.");
							}
						}
						uint id = record2.Id;
						bool flag = ((id == 5248 || id == 5280) ? true : false);
						string text = ((flag && (record2.Flags & 0x1C000000) == 469762048) ? "sealed UCP CNT record" : "encrypted CNT record");
						string text2 = relative;
						string text3 = text;
						string text4;
						if (File.Exists(existing))
						{
							text4 = (name.EndsWith(".ucp", StringComparison.OrdinalIgnoreCase) ? "; local UCP structure validated and retained)" : "; existing local file retained, not validated)");
						}
						else
						{
							text4 = "; no local file exists, recover it from the console/dump)";
						}
						string text5 = text2 + " (" + text3 + text4;
						skipped.Add(text5);
						log?.Invoke("Skipped " + text5);
						continue;
					}
					string target = SafePath(source, relative);
					RejectLinks(source, target);
					string staged = SafePath(stage, relative);
					Directory.CreateDirectory(Path.GetDirectoryName(staged));
					byte[] data = ((record2.Id == 8192) ? paramBytes : ReadRecord(input, record2, 134217728));
					ValidatePayload(name, data);
					if (File.Exists(target) && FilesEqual(target, data))
					{
						log?.Invoke($"Unchanged {relative} ({data.Length:N0} bytes; already identical)");
						continue;
					}
					await File.WriteAllBytesAsync(staged, data, cancellationToken);
					string text6 = null;
					if (File.Exists(target))
					{
						text6 = SafePath(originals, relative);
						Directory.CreateDirectory(Path.GetDirectoryName(text6));
						File.Copy(target, text6, overwrite: false);
					}
					changes.Add((relative, staged, target, text6));
					log?.Invoke($"Will restore {relative} ({data.Length:N0} bytes; " + ((text6 == null) ? "new file)" : "existing file backed up)"));
				}
			}
			log?.Invoke($"Restore plan: {changes.Count} file(s), {skipped.Count} protected record(s) skipped.");
			foreach (var item2 in changes)
			{
				cancellationToken.ThrowIfCancellationRequested();
				RejectLinks(source, item2.Target);
				if ((item2.Original == null) ? File.Exists(item2.Target) : (!FileHashEqual(item2.Target, item2.Original)))
				{
					throw new IOException("A source metadata file changed during recovery: " + item2.Target);
				}
				Directory.CreateDirectory(Path.GetDirectoryName(item2.Target));
				File.Move(item2.Stage, item2.Target, overwrite: true);
				applied.Add((item2.Target, item2.Original));
				restored.Add(item2.Relative);
				log?.Invoke("Restored " + item2.Relative);
			}
			cancellationToken.ThrowIfCancellationRequested();
			JsonObject jsonObject2 = new JsonObject
			{
				["contentId"] = contentId,
				["contentVersion"] = version,
				["sourceUrl"] = download.Uri.AbsoluteUri,
				["sha256"] = hash,
				["preserveLocalRuntimeSettings"] = !options.RestoreOriginalRuntimeSettings,
				["restored"] = PathsJson(restored),
				["skipped"] = PathsJson(skipped)
			};
			await File.WriteAllTextAsync(Path.Combine(backup, "recovery.json"), jsonObject2.ToJsonString(new JsonSerializerOptions
			{
				WriteIndented = true
			}), cancellationToken);
			if (Directory.Exists(stage))
			{
				Directory.Delete(stage, recursive: true);
			}
			log?.Invoke("Backup and downloaded metadata: " + backup);
			return new ProsperoMetadataRecoveryResult(backup, package, restored, skipped);
		}
		catch (Exception ex)
		{
			List<Exception> list2 = new List<Exception>();
			foreach (var item3 in applied.AsEnumerable().Reverse())
			{
				try
				{
					if (item3.Original == null)
					{
						File.Delete(item3.Target);
					}
					else
					{
						File.Copy(item3.Original, item3.Target, overwrite: true);
					}
				}
				catch (Exception item)
				{
					list2.Add(item);
				}
			}
			if (list2.Count != 0)
			{
				throw new IOException("Recovery failed and rollback could not finish. Originals are in " + originals, new AggregateException(new Exception[1] { ex }.Concat(list2)));
			}
			throw;
		}
	}

	private static async Task<Download> ResolveDownloadAsync(HttpClient client, Uri url, string contentId, string version, CancellationToken token)
	{
		if (url.AbsolutePath.EndsWith("_sc.pkg", StringComparison.OrdinalIgnoreCase))
		{
			return new Download(url, null, null);
		}
		if (url.AbsolutePath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
		{
			using XmlReader reader = XmlReader.Create(new MemoryStream(await SmallDownloadAsync(client, url, 2097152, token)), new XmlReaderSettings
			{
				DtdProcessing = DtdProcessing.Prohibit,
				XmlResolver = null,
				MaxCharactersInDocument = 2097152L
			});
			List<XElement> source = (from e in (from e in XDocument.Load(reader).Descendants()
					where e.Name.LocalName == "app_tag" && (string?)e.Attribute("content_id") == contentId
					select e).SelectMany((XElement e) => e.Elements())
				where e.Name.LocalName == "package"
				select e).ToList();
			List<XElement> list = source.Where((XElement e) => (string?)e.Attribute("content_ver") == version).ToList();
			if (list.Count != 1)
			{
				throw new InvalidDataException("versionFileUri does not offer the dump version " + version + ". Available: " + string.Join(", ", source.Select((XElement e) => (string?)e.Attribute("content_ver"))) + ". Supply a manifest/_sc.pkg URL for the exact dump version; game data is not upgraded by metadata recovery.");
			}
			url = HttpUri(((string?)list[0].Attribute("manifest_url")) ?? throw new InvalidDataException("Version XML has no manifest_url."), url);
		}
		using JsonDocument jsonDocument = JsonDocument.Parse(JsonBytes(await SmallDownloadAsync(client, url, 8388608, token)));
		List<JsonElement> list2 = (from p in jsonDocument.RootElement.GetProperty("pieces").EnumerateArray()
			where new Uri(url, p.GetProperty("url").GetString()).AbsolutePath.EndsWith("_sc.pkg", StringComparison.OrdinalIgnoreCase)
			select p).ToList();
		if (list2.Count != 1)
		{
			throw new InvalidDataException("Manifest must contain exactly one metadata _sc.pkg piece.");
		}
		JsonElement jsonElement = list2[0];
		string text = jsonElement.GetProperty("hashValue").GetString() ?? "";
		if (text.Length != 64 || !text.All(Uri.IsHexDigit))
		{
			throw new InvalidDataException("Invalid metadata piece SHA-256.");
		}
		return new Download(HttpUri(jsonElement.GetProperty("url").GetString(), url), jsonElement.GetProperty("fileSize").GetInt64(), text);
	}

	private static Uri HttpUri(string text, Uri? parent = null)
	{
		Uri uri = (((object)parent == null) ? new Uri(text, UriKind.Absolute) : new Uri(parent, text));
		if ((uri.Scheme != "https" && uri.Scheme != "http") || !string.IsNullOrEmpty(uri.UserInfo))
		{
			throw new InvalidDataException("Only HTTP(S) metadata URLs without embedded credentials are supported.");
		}
		return uri;
	}

	private static async Task<HttpResponseMessage> GetAsync(HttpClient client, Uri uri, CancellationToken token)
	{
		int hop = 0;
		while (hop < 6)
		{
			HttpResponseMessage httpResponseMessage = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
			int statusCode = (int)httpResponseMessage.StatusCode;
			if (statusCode >= 300 && statusCode <= 399)
			{
				Uri location = httpResponseMessage.Headers.Location;
				if ((object)location != null)
				{
					Uri uri2 = HttpUri(location.ToString(), uri);
					httpResponseMessage.Dispose();
					if (uri.Scheme == "https" && uri2.Scheme != "https")
					{
						throw new HttpRequestException("HTTPS metadata redirect attempted to downgrade to HTTP.");
					}
					uri = uri2;
					hop++;
					continue;
				}
			}
			if (!httpResponseMessage.IsSuccessStatusCode)
			{
				HttpStatusCode statusCode2 = httpResponseMessage.StatusCode;
				httpResponseMessage.Dispose();
				throw new HttpRequestException($"Metadata request failed: HTTP {(int)statusCode2} ({uri}).");
			}
			return httpResponseMessage;
		}
		throw new HttpRequestException("Too many metadata redirects.");
	}

	private static async Task<byte[]> SmallDownloadAsync(HttpClient client, Uri uri, int limit, CancellationToken token)
	{
		using HttpResponseMessage response = await GetAsync(client, uri, token);
		using Stream input = await response.Content.ReadAsStreamAsync(token);
		using MemoryStream output = new MemoryStream();
		byte[] buffer = new byte[65536];
		int num;
		while ((num = await input.ReadAsync(buffer, token)) != 0)
		{
			if (output.Length + num > limit)
			{
				throw new InvalidDataException("Metadata document exceeds its size limit.");
			}
			output.Write(buffer, 0, num);
		}
		return output.ToArray();
	}

	private static async Task<string> DownloadPackageAsync(HttpClient client, Download download, string path, long limit, Action<string>? log, CancellationToken token)
	{
		using HttpResponseMessage response = await GetAsync(client, download.Uri, token);
		long? length = response.Content.Headers.ContentLength;
		if (length > limit || (download.Size.HasValue && length.HasValue && download.Size != length))
		{
			throw new InvalidDataException("Metadata download size differs from the manifest or exceeds the limit.");
		}
		using Stream input = await response.Content.ReadAsStreamAsync(token);
		using FileStream output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
		using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		byte[] buffer = new byte[65536];
		long total = 0L;
		int previous = -1;
		while (true)
		{
			int num;
			int read = (num = await input.ReadAsync(buffer, token));
			if (num == 0)
			{
				break;
			}
			total += read;
			if (total > limit || (download.Size.HasValue && total > download.Size))
			{
				throw new InvalidDataException("Metadata download exceeds its declared size.");
			}
			await output.WriteAsync(buffer.AsMemory(0, read), token);
			hash.AppendData(buffer, 0, read);
			long? num2 = download.Size ?? length;
			if (num2 > 0)
			{
				int num3 = (int)(total * 100 / num2.Value);
				if (num3 / 5 != previous / 5)
				{
					log?.Invoke($"Metadata download {num3}% ({total:N0} bytes)");
				}
				previous = num3;
			}
		}
		string text = Convert.ToHexString(hash.GetHashAndReset());
		if ((download.Size.HasValue && total != download.Size) || (download.Sha256 != null && !text.Equals(download.Sha256, StringComparison.OrdinalIgnoreCase)))
		{
			throw new InvalidDataException("Metadata package size/SHA-256 verification failed. Source files were not changed.");
		}
		return text;
	}

	private static List<Record> ReadRecords(FileStream input, string contentId)
	{
		byte[] array = new byte[128];
		input.ReadExactly(array);
		if (!array.AsSpan(0, 4).SequenceEqual("\u007fCNT"u8))
		{
			throw new InvalidDataException("Downloaded _sc.pkg does not start with a CNT header.");
		}
		if (Encoding.ASCII.GetString(array, 64, 48).TrimEnd('\0') != contentId)
		{
			throw new InvalidDataException("Metadata CNT contentId differs from the source dump.");
		}
		uint num = BinaryPrimitives.ReadUInt32BigEndian(array.AsSpan(16));
		uint num2 = BinaryPrimitives.ReadUInt32BigEndian(array.AsSpan(24));
		bool flag = ((num > 65536 || num == 0) ? true : false);
		if (flag || num2 + (long)num * 32L > input.Length)
		{
			throw new InvalidDataException("Invalid CNT entry table.");
		}
		List<Record> list = new List<Record>();
		HashSet<uint> hashSet = new HashSet<uint>();
		input.Position = num2;
		byte[] array2 = new byte[32];
		List<uint> list2 = new List<uint>();
		for (int i = 0; i < num; i++)
		{
			input.ReadExactly(array2);
			uint num3 = BinaryPrimitives.ReadUInt32BigEndian(array2);
			if (!hashSet.Add(num3))
			{
				throw new InvalidDataException("Duplicate CNT record ID.");
			}
			uint num4 = BinaryPrimitives.ReadUInt32BigEndian(array2.AsSpan(16));
			uint num5 = BinaryPrimitives.ReadUInt32BigEndian(array2.AsSpan(20));
			if (num5 > int.MaxValue || (long)num4 + (long)num5 > input.Length)
			{
				throw new InvalidDataException("CNT record range exceeds the metadata piece.");
			}
			list.Add(new Record(num3, BinaryPrimitives.ReadUInt32BigEndian(array2.AsSpan(8)), num4, (int)num5, null));
			list2.Add(BinaryPrimitives.ReadUInt32BigEndian(array2.AsSpan(4)));
		}
		Record record = list.FirstOrDefault((Record r) => r.Id == 512);
		if ((object)record != null)
		{
			byte[] array3 = ReadRecord(input, record, 4194304);
			for (int num6 = 0; num6 < list.Count; num6++)
			{
				uint num7 = list2[num6];
				if (num7 != 0 && num7 < array3.Length)
				{
					int num8 = Array.IndexOf(array3, (byte)0, (int)num7);
					if (num8 < 0)
					{
						throw new InvalidDataException("Unterminated CNT filename.");
					}
					list[num6] = list[num6] with
					{
						Name = Encoding.ASCII.GetString(array3, (int)num7, num8 - (int)num7)
					};
				}
			}
		}
		return list;
	}

	private static byte[] ReadRecord(FileStream input, Record record, int maximum)
	{
		if (record.Size > maximum)
		{
			throw new InvalidDataException("Metadata record exceeds its size limit.");
		}
		byte[] array = new byte[record.Size];
		input.Position = record.Offset;
		input.ReadExactly(array);
		return array;
	}

	private static string? RecoveryName(Record record)
	{
		if (Names.TryGetValue(record.Id, out string value))
		{
			return value;
		}
		uint id = record.Id;
		if (id >= 4705)
		{
			if (id >= 4801)
			{
				if (id >= 12304)
				{
					if (id <= 12431)
					{
						goto IL_0087;
					}
				}
				else if (id <= 4831)
				{
					goto IL_0087;
				}
			}
			else if (id >= 4737)
			{
				if (id <= 4767)
				{
					goto IL_0087;
				}
			}
			else if (id <= 4735)
			{
				goto IL_0087;
			}
		}
		else if (id >= 4673)
		{
			if (id <= 4703)
			{
				goto IL_0087;
			}
		}
		else if (id >= 4609 && id <= 4639)
		{
			goto IL_0087;
		}
		bool flag = false;
		goto IL_008d;
		IL_008d:
		if (flag)
		{
			if (record.Name == null)
			{
				return null;
			}
			return record.Name.Replace('\\', '/').Replace("sce_sys/", "", StringComparison.Ordinal);
		}
		return null;
		IL_0087:
		flag = true;
		goto IL_008d;
	}

	private static bool IsProtectedRecord(Record record)
	{
		bool flag = (record.Flags & 0x80000000u) != 0;
		if (!flag)
		{
			uint id = record.Id;
			bool flag2 = ((id == 5248 || id == 5280) ? true : false);
			flag = flag2 && (record.Flags & 0x1C000000) == 469762048;
		}
		return flag;
	}

	private static void ValidatePayload(string name, byte[] data)
	{
		if (name.EndsWith(".ucp", StringComparison.OrdinalIgnoreCase))
		{
			if (!ProsperoUcp.Validate(data, out string error))
			{
				throw new InvalidDataException("Invalid recovered UCP " + name + ": " + error);
			}
			if (!ProsperoUcp.VerifyDigest(data))
			{
				throw new InvalidDataException("Invalid recovered UCP " + name + ": SHA-1 digest mismatch.");
			}
		}
		if ((name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && !data.AsSpan().StartsWith(new byte[8] { 137, 80, 78, 71, 13, 10, 26, 10 })) || (name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && !data.AsSpan().StartsWith("DDS "u8)))
		{
			throw new InvalidDataException("Unexpected image format for " + name);
		}
		if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
		{
			using (JsonDocument.Parse(JsonBytes(data)))
			{
			}
		}
	}

	private static bool FilesEqual(string path, byte[] data)
	{
		if (new FileInfo(path).Length != data.Length)
		{
			return false;
		}
		using FileStream source = File.OpenRead(path);
		return SHA256.HashData(source).AsSpan().SequenceEqual(SHA256.HashData(data));
	}

	private static ReadOnlyMemory<byte> JsonBytes(byte[] data)
	{
		return data.AsMemory(data.AsSpan().StartsWith("\ufeff"u8) ? 3 : 0);
	}

	private static JsonArray PathsJson(IEnumerable<string> paths)
	{
		JsonArray jsonArray = new JsonArray();
		foreach (string path in paths)
		{
			jsonArray.Add((JsonNode?)path);
		}
		return jsonArray;
	}

	private static bool FileHashEqual(string path, string original)
	{
		if (!File.Exists(path) || new FileInfo(path).Length != new FileInfo(original).Length)
		{
			return false;
		}
		using FileStream source = File.OpenRead(path);
		using FileStream source2 = File.OpenRead(original);
		return SHA256.HashData(source).AsSpan().SequenceEqual(SHA256.HashData(source2));
	}

	private static string Required(JsonObject node, string name)
	{
		string text = node[name]?.GetValue<string>();
		if (text == null || text.Length <= 0)
		{
			throw new InvalidDataException("param.json is missing " + name + ".");
		}
		return text;
	}

	private static string SafePath(string root, string relative)
	{
		if (relative.IndexOf(':') >= 0 || relative.IndexOf('\0') >= 0 || relative.Replace('\\', '/').Split('/').Any((string p) =>
		{
			switch (p)
			{
			default:
				if (p.Length != 0)
				{
					break;
				}
				goto case "..";
			case "..":
			case ".":
				return true;
			case null:
				break;
			}
			return false;
		}))
		{
			throw new InvalidDataException("Unsafe metadata path: " + relative);
		}
		string fullPath = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
		if (!fullPath.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
		{
			throw new InvalidDataException("Metadata path escapes its destination.");
		}
		return fullPath;
	}

	private static void RejectLinks(string root, string target)
	{
		string text = Path.GetFullPath(target);
		while (text != null)
		{
			if ((File.Exists(text) || Directory.Exists(text)) && (File.GetAttributes(text) & FileAttributes.ReparsePoint) != 0)
			{
				throw new IOException("Metadata recovery does not follow links: " + text);
			}
			if (!text.Equals(root, StringComparison.OrdinalIgnoreCase))
			{
				text = Path.GetDirectoryName(text);
				continue;
			}
			break;
		}
	}
}
