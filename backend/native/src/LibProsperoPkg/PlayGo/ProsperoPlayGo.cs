// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
// Changed for PS5 UltraPack by Knutwurst (2026): the "ultrapack:" comments, see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using ImageMagick;
using LibProsperoPkg.GP5;
using LibProsperoPkg.PFS;
using LibProsperoPkg.Util;

namespace LibProsperoPkg.PlayGo;

public static class ProsperoPlayGo
{
	public readonly record struct Counts(int ChunkCount, int ScenarioCount);

	public sealed record ScenarioMetadata(int ScenarioCount, int DefaultScenarioId, string DefaultLanguage, IReadOnlyList<string> Labels, ulong? ChunkLanguageMask, string? ChunkDefaultLanguage);

	public sealed record LanguageChunkLayout(IReadOnlyList<ulong> MainChunkSizes, IReadOnlyList<ulong> ChunkLanguageMasks);

	public sealed record ChunkExtent(ulong Offset, ulong Size, IReadOnlyList<byte> Chunks);

	public sealed class SourceLayout
	{
		private readonly ulong seed;

		private readonly ulong key;

		private readonly Dictionary<string, byte> directoryChunks;

		public IReadOnlyList<string> Labels { get; }

		public IReadOnlyList<ulong> LanguageMasks { get; }

		public IReadOnlyDictionary<ulong, byte> FileChunks { get; }

		public ulong LanguageMask { get; }

		internal SourceLayout(string[] labels, ulong[] masks, Dictionary<ulong, byte> files, ulong seed = 10577419142525243217uL, ulong key = 701355796979237965uL, Dictionary<string, byte>? directories = null)
		{
			Labels = Array.AsReadOnly(labels);
			LanguageMasks = Array.AsReadOnly(masks);
			FileChunks = new ReadOnlyDictionary<ulong, byte>(files);
			LanguageMask = masks.Aggregate(0uL, (ulong mask, ulong value) => mask | value);
			this.seed = seed;
			this.key = key;
			directoryChunks = ((directories == null) ? new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase) : new Dictionary<string, byte>(directories, StringComparer.OrdinalIgnoreCase));
		}

		public ulong HashPath(string path)
		{
			return ProsperoPs5FlatPathTable.HashPath(path, seed, key);
		}

		public byte? ChunkOf(string path)
		{
			return ResolveChunk(path, HashPath(path));
		}

		private byte? ResolveChunk(string path, ulong hash)
		{
			if (FileChunks.TryGetValue(hash, out var value))
			{
				return value;
			}
			if (directoryChunks.Count == 0)
			{
				return null;
			}
			ReadOnlySpan<char> span = MemoryExtensions.TrimStart(path.Contains('\\') ? path.Replace('\\', '/') : path, '/');
			Dictionary<string, byte>.AlternateLookup<ReadOnlySpan<char>> alternateLookup = directoryChunks.GetAlternateLookup<ReadOnlySpan<char>>();
			for (int num = span.LastIndexOf('/'); num >= 0; num = span.Slice(0, num).LastIndexOf('/'))
			{
				if (alternateLookup.TryGetValue(span.Slice(0, num + 1), out value))
				{
					return value;
				}
			}
			if (!alternateLookup.TryGetValue(ReadOnlySpan<char>.Empty, out value))
			{
				return null;
			}
			return value;
		}

		public byte[] AssignFiles(IReadOnlyList<string> paths, Action<string>? log = null)
		{
			byte[] array = new byte[paths.Count];
			HashSet<ulong> hashSet = ((log == null) ? null : new HashSet<ulong>(Math.Min(paths.Count, FileChunks.Count)));
			int num = 0;
			List<string> list = new List<string>(5);
			for (int i = 0; i < paths.Count; i++)
			{
				ulong num2 = HashPath(paths[i]);
				byte? b = ResolveChunk(paths[i], num2);
				if (b.HasValue)
				{
					byte valueOrDefault = b.GetValueOrDefault();
					array[i] = valueOrDefault;
					hashSet?.Add(num2);
					continue;
				}
				num++;
				if (list.Count < 5)
				{
					list.Add(paths[i]);
				}
			}
			if (log == null)
			{
				return array;
			}
			log($"PlayGo: retained {Labels.Count} source chunks; {paths.Count - num} of {paths.Count} input files matched the source map.");
			if (num != 0)
			{
				log?.Invoke($"PlayGo: {num} unmapped file(s) assigned to chunk 0: " + string.Join(", ", list));
			}
			HashSet<ulong> hashSet2 = new HashSet<ulong>(IgnoredSourcePaths.Select(HashPath));
			int[] array2 = new int[Labels.Count];
			int[] array3 = new int[Labels.Count];
			foreach (KeyValuePair<ulong, byte> fileChunk in FileChunks)
			{
				if (!hashSet2.Contains(fileChunk.Key))
				{
					array2[fileChunk.Value]++;
					if (!hashSet.Contains(fileChunk.Key))
					{
						array3[fileChunk.Value]++;
					}
				}
			}
			for (int j = 0; j < array3.Length; j++)
			{
				if (array3[j] != 0)
				{
					log?.Invoke($"[Warn] PlayGo chunk {j} ({Labels[j]}) is missing {array3[j]} of {array2[j]} source file(s); its declared data set is incomplete.");
				}
			}
			return array;
		}
	}

	private readonly record struct LayoutSection(string Name, int Offset, int Size)
	{
		public int End => checked(Offset + Size);
	}

	public const int DefaultChunkCount = 100;

	public const int MaxChunkCount = 255;

	public const int MaxScenarioCount = 5;

	public const int ChunkDatSize = 416;

	public const int FicmHeaderSize = 16;

	private const string RightSprxResource = "LibProsperoPkg.PlayGo.Data.right.sprx";

	public const int ChunkCrcBlockSize = 65536;

	public const int HashTableTableOffset = 56;

	private static readonly byte[][] HashTableEntries = new byte[5][]
	{
		new byte[8] { 142, 84, 203, 77, 74, 246, 48, 14 },
		new byte[8] { 242, 191, 246, 39, 185, 143, 136, 83 },
		new byte[8] { 203, 220, 198, 62, 236, 179, 196, 174 },
		new byte[8] { 11, 244, 233, 197, 218, 248, 201, 174 },
		new byte[8] { 76, 247, 12, 8, 23, 77, 203, 211 }
	};

	public const int HashTableEntrySize = 8;

	private static readonly string[] IgnoredSourcePaths = new string[33]
	{
		"sce_sys/about/right.sprx", "sce_sys/keystone", "sce_sys/pfs-version.dat", "sce_sys/param.json", "sce_sys/nptitle.dat", "sce_sys/license.dat", "sce_sys/license.info", "sce_sys/disc_info.dat", "sce_sys/ext_info.dat", "sce_sys/imagedigs.dat",
		"sce_sys/playgo-chunk.dat", "sce_sys/playgo-ficm.dat", "sce_sys/playgo-hash-table.dat", "sce_sys/playgo-scenario.json", "sce_sys/playgo-chunk.crc", "sce_sys/playgo-manifest.xml", "sce_sys/pfsimage.xml", "sce_sys/pfs-region-hints.json", "sce_sys/param.sfo", "sce_sys/param_cp_values.json",
		"sce_sys/pronunciation.sig", "sce_sys/lem_notification.dat", "sce_sys/origin-deltainfo.dat", "sce_sys/target-deltainfo.dat", "sce_sys/origin-param.json", "sce_sys/target-param.json", "sce_sys/origin-relocinfo.dat", "sce_sys/target-relocinfo.dat", "fakelib/libSceAmpr.sprx", "fakelib/libScePlayGo.sprx",
		"ampr_emu.index", "entitlements.txt", "entitlement_key.dat"
	};

	private const int LayoutHeaderSize = 256;

	private static ReadOnlySpan<byte> HashTablePrefix => new byte[16]
	{
		81, 79, 162, 38, 171, 138, 202, 146, 77, 196,
		27, 164, 97, 183, 187, 9
	};

	public static ScenarioMetadata ReadScenarioMetadata(ReadOnlySpan<byte> data)
	{
		JsonDocument jsonDocument;
		try
		{
			jsonDocument = JsonDocument.Parse(data.ToArray());
		}
		catch (JsonException innerException)
		{
			throw new InvalidDataException("playgo-scenario.json is not valid JSON.", innerException);
		}
		using (jsonDocument)
		{
			JsonElement rootElement = jsonDocument.RootElement;
			if (rootElement.ValueKind != JsonValueKind.Object || !rootElement.TryGetProperty("scenarioCount", out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var value2) || !rootElement.TryGetProperty("scenarioDefaultId", out var value3) || value3.ValueKind != JsonValueKind.Number || !value3.TryGetInt32(out var value4) || !rootElement.TryGetProperty("scenarioDefaultLanguage", out var value5) || value5.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value5.GetString()))
			{
				throw new InvalidDataException("playgo-scenario.json requires scenarioCount, scenarioDefaultId and scenarioDefaultLanguage.");
			}
			bool flag = ((value2 < 1 || value2 > 5) ? true : false);
			if (flag || value4 < 0 || value4 >= value2)
			{
				throw new InvalidDataException($"Unsupported PlayGo scenario metadata: {value2} scenarios, default {value4}.");
			}
			ValidateScenarioJson(data, value2, value4);
			string text = value5.GetString();
			string[] array = (from id in Enumerable.Range(0, value2)
				select $"Scenario #{id}").ToArray();
			foreach (JsonElement item in rootElement.GetProperty("scenarios").EnumerateArray())
			{
				int @int = item.GetProperty("id").GetInt32();
				if (item.GetProperty(text).TryGetProperty("title", out var value6) && value6.ValueKind == JsonValueKind.String)
				{
					string text2 = value6.GetString();
					if (text2 != null && !string.IsNullOrWhiteSpace(text2) && !text2.Contains('\0'))
					{
						array[@int] = text2.Trim();
					}
				}
			}
			ulong? chunkLanguageMask = null;
			string chunkDefaultLanguage = null;
			if (rootElement.TryGetProperty("chunkSupportedLanguages", out var value7))
			{
				if (value7.ValueKind != JsonValueKind.Array || value7.GetArrayLength() == 0)
				{
					throw new InvalidDataException("playgo-scenario.json chunkSupportedLanguages must be a non-empty array.");
				}
				List<string> list = new List<string>();
				foreach (JsonElement item2 in value7.EnumerateArray())
				{
					if (item2.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item2.GetString()))
					{
						throw new InvalidDataException("playgo-scenario.json chunkSupportedLanguages contains an invalid language.");
					}
					list.Add(item2.GetString());
				}
				try
				{
					chunkLanguageMask = ProsperoPlayGoLanguages.FromCodes(list);
				}
				catch (ArgumentException innerException2)
				{
					throw new InvalidDataException("playgo-scenario.json contains an unsupported chunk language.", innerException2);
				}
				string chunkDefaultLanguage2 = ((rootElement.TryGetProperty("chunkDefaultLanguage", out var value8) && value8.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value8.GetString())) ? value8.GetString() : text);
				ProsperoPlayGoLanguages.Language language = ProsperoPlayGoLanguages.Supported.FirstOrDefault((ProsperoPlayGoLanguages.Language language2) => string.Equals(language2.Code, chunkDefaultLanguage2, StringComparison.OrdinalIgnoreCase));
				if ((object)language == null || (chunkLanguageMask.Value & language.Mask) == 0L)
				{
					throw new InvalidDataException("playgo-scenario.json chunkDefaultLanguage is not present in chunkSupportedLanguages.");
				}
				chunkDefaultLanguage = language.Code;
			}
			return new ScenarioMetadata(value2, value4, text, array, chunkLanguageMask, chunkDefaultLanguage);
		}
	}

	public static Counts ReadSourceCounts(string? chunkPath, string? scenarioPath, int fallbackChunkCount = 100)
	{
		int num = fallbackChunkCount;
		int value = 1;
		if (chunkPath != null)
		{
			using FileStream fileStream = File.OpenRead(chunkPath);
			Span<byte> buffer = stackalloc byte[24];
			fileStream.ReadExactly(buffer);
			if (!buffer.Slice(0, 4).SequenceEqual("plgx"u8))
			{
				goto IL_00bf;
			}
			if (BinaryPrimitives.ReadUInt16LittleEndian(buffer[4..]) != 4096)
			{
				goto IL_00bf;
			}
			if (BinaryPrimitives.ReadUInt16LittleEndian(buffer[6..]) != 0 || fileStream.Length < 256)
			{
				goto IL_00bf;
			}
			if (BinaryPrimitives.ReadUInt32LittleEndian(buffer[16..]) != fileStream.Length)
			{
				goto IL_00bf;
			}
			num = BinaryPrimitives.ReadUInt16LittleEndian(buffer[10..]);
			value = BinaryPrimitives.ReadUInt16LittleEndian(buffer[14..]);
			goto end_IL_0011;
			IL_00bf:
			throw new InvalidDataException("Invalid PS5 playgo-chunk.dat header.");
			end_IL_0011:;
		}
		else if (scenarioPath != null)
		{
			using FileStream utf8Json = File.OpenRead(scenarioPath);
			using JsonDocument jsonDocument = JsonDocument.Parse(utf8Json);
			if (jsonDocument.RootElement.ValueKind != JsonValueKind.Object || !jsonDocument.RootElement.TryGetProperty("scenarioCount", out var value2) || value2.ValueKind != JsonValueKind.Number || !value2.TryGetInt32(out value))
			{
				throw new InvalidDataException("playgo-scenario.json requires an integer scenarioCount.");
			}
		}
		// ultrapack: up to 1000 PlayGo chunks, the limit of the format (was 255)
		bool flag = ((num < 1 || num > 1000) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			bool flag3 = ((value < 1 || value > 5) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			throw new InvalidDataException($"Unsupported PlayGo counts: {num} chunks, {value} scenarios.");
		}
		return new Counts(num, value);
	}

	public static Counts ReadChunkCounts(ReadOnlySpan<byte> data)
	{
		if (data.Length >= 256 && data.Slice(0, 4).SequenceEqual("plgx"u8))
		{
			if (BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) == 4096)
			{
				if (BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) == 0)
				{
					if (BinaryPrimitives.ReadUInt32LittleEndian(data[16..]) == data.Length)
					{
						int num = BinaryPrimitives.ReadUInt16LittleEndian(data[10..]);
						int num2 = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
						// ultrapack: up to 1000 chunks (was 255)
						bool flag = ((num < 1 || num > 1000) ? true : false);
						bool flag2 = flag;
						if (!flag2)
						{
							bool flag3 = ((num2 < 1 || num2 > 5) ? true : false);
							flag2 = flag3;
						}
						if (flag2)
						{
							throw new InvalidDataException($"Unsupported PlayGo counts: {num} chunks, {num2} scenarios.");
						}
						return new Counts(num, num2);
					}
				}
			}
		}
		throw new InvalidDataException("Invalid PS5 playgo-chunk.dat header.");
	}

	public static byte[] BuildScenarioJson(int scenarioCount, ulong languageMask = ulong.MaxValue, int defaultScenarioId = 0)
	{
		if ((scenarioCount < 1 || scenarioCount > 5) ? true : false)
		{
			throw new ArgumentOutOfRangeException("scenarioCount");
		}
		if (defaultScenarioId < 0 || defaultScenarioId >= scenarioCount)
		{
			throw new ArgumentOutOfRangeException("defaultScenarioId");
		}
		string code = ProsperoPlayGoLanguages.DefaultLanguage(languageMask).Code;
		using MemoryStream memoryStream = new MemoryStream();
		using (Utf8JsonWriter utf8JsonWriter = new Utf8JsonWriter(memoryStream))
		{
			utf8JsonWriter.WriteStartObject();
			utf8JsonWriter.WriteNumber("scenarioCount", scenarioCount);
			utf8JsonWriter.WriteNumber("scenarioDefaultId", defaultScenarioId);
			utf8JsonWriter.WriteString("scenarioDefaultLanguage", code);
			utf8JsonWriter.WriteStartArray("scenarios");
			for (int i = 0; i < scenarioCount; i++)
			{
				utf8JsonWriter.WriteStartObject();
				utf8JsonWriter.WriteNumber("id", i);
				utf8JsonWriter.WriteString("type", "playmode");
				foreach (ProsperoPlayGoLanguages.Language item in ProsperoPlayGoLanguages.Supported.Where((ProsperoPlayGoLanguages.Language l) => (l.Mask & languageMask) != 0))
				{
					utf8JsonWriter.WriteStartObject(item.Code);
					utf8JsonWriter.WriteString("title", $"Scenario #{i}");
					utf8JsonWriter.WriteString("description", $"Scenario #{i}");
					utf8JsonWriter.WriteEndObject();
				}
				utf8JsonWriter.WriteEndObject();
			}
			utf8JsonWriter.WriteEndArray();
			utf8JsonWriter.WriteString("chunkDefaultLanguage", code);
			utf8JsonWriter.WriteStartArray("chunkSupportedLanguages");
			foreach (ProsperoPlayGoLanguages.Language item2 in ProsperoPlayGoLanguages.Supported.Where((ProsperoPlayGoLanguages.Language language) => (language.Mask & languageMask) != 0))
			{
				utf8JsonWriter.WriteStringValue(item2.Code);
			}
			utf8JsonWriter.WriteEndArray();
			utf8JsonWriter.WriteEndObject();
		}
		return memoryStream.ToArray();
	}

	public static byte[] BuildScenarioPng()
	{
		using MagickImage magickImage = new MagickImage(new MagickColor("#283c50"), 1008u, 1008u);
		magickImage.Strip();
		return magickImage.ToByteArray(MagickFormat.Png24);
	}

	public static byte[] BuildChunkCrc(ReadOnlySpan<byte> finalizedMountImage)
	{
		if (finalizedMountImage.Length == 0)
		{
			return Array.Empty<byte>();
		}
		int num = (finalizedMountImage.Length + 65536 - 1) / 65536;
		byte[] array = new byte[num * 4];
		for (int i = 0; i < num; i++)
		{
			int num2 = i * 65536;
			int length = Math.Min(65536, finalizedMountImage.Length - num2);
			uint value = ProsperoCrc32C.Compute(finalizedMountImage.Slice(num2, length));
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(i * 4), value);
		}
		return array;
	}

	public static byte[] BuildChunkCrc(Stream finalizedMountImage, long length, CancellationToken cancellationToken = default(CancellationToken), Action<string>? progressLogger = null)
	{
		ArgumentNullException.ThrowIfNull(finalizedMountImage, "finalizedMountImage");
		if (!finalizedMountImage.CanRead || !finalizedMountImage.CanSeek)
		{
			throw new ArgumentException("Finalized mount-image stream must be readable and seekable.", "finalizedMountImage");
		}
		if (length < 0 || length > finalizedMountImage.Length - finalizedMountImage.Position)
		{
			throw new ArgumentOutOfRangeException("length");
		}
		if (length == 0L)
		{
			return Array.Empty<byte>();
		}
		long num = checked(length + 65536 - 1) / 65536;
		if (num > 536870911)
		{
			throw new InvalidDataException("Mount image has too many blocks for a CRC table.");
		}
		byte[] array = new byte[checked((int)num * 4)];
		byte[] array2 = new byte[65536];
		long position = finalizedMountImage.Position;
		ProsperoProgressReporter prosperoProgressReporter = new ProsperoProgressReporter(progressLogger, "PlayGo mount-image CRC table", length, 1L);
		try
		{
			long num2 = length;
			for (int i = 0; i < (int)num; i++)
			{
				cancellationToken.ThrowIfCancellationRequested();
				int num3 = (int)Math.Min(array2.Length, num2);
				finalizedMountImage.ReadExactly(array2.AsSpan(0, num3));
				uint value = ProsperoCrc32C.Compute(array2.AsSpan(0, num3));
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(i * 4), value);
				num2 -= num3;
				prosperoProgressReporter.Report(length - num2);
			}
			return array;
		}
		finally
		{
			finalizedMountImage.Position = position;
		}
	}

	public static byte[] BuildChunkDat(string contentId, ulong chunkDataSize = 0uL, ulong chunkTailSize = 0uL, bool publisherNwonly = false, bool includePublisherLabels = false, int chunkCount = 1, int scenarioCount = 1, int initialChunkCount = 1, ulong languageMask = ulong.MaxValue, int defaultScenarioId = 0, IReadOnlyList<string>? scenarioLabels = null)
	{
		ProsperoPlayGoLanguages.Validate(languageMask);
		ArgumentException.ThrowIfNullOrEmpty(contentId, "contentId");
		if (contentId.Length != 36)
		{
			throw new ArgumentException("Content id must be exactly 36 characters.", "contentId");
		}
		if ((chunkCount < 1 || chunkCount > 255) ? true : false)
		{
			throw new ArgumentOutOfRangeException("chunkCount", "PlayGo chunk count must be in the range 1..255.");
		}
		if (initialChunkCount < 1 || initialChunkCount > chunkCount)
		{
			throw new ArgumentOutOfRangeException("initialChunkCount");
		}
		if (defaultScenarioId < 0 || defaultScenarioId >= scenarioCount)
		{
			throw new ArgumentOutOfRangeException("defaultScenarioId");
		}
		if (scenarioLabels != null && scenarioLabels.Count != scenarioCount)
		{
			throw new ArgumentException("Scenario label count does not match scenarioCount.", "scenarioLabels");
		}
		if (chunkCount > 1 || scenarioCount != 1 || scenarioLabels != null)
		{
			return BuildMultiChunkDat(contentId, PlaceMainExtentInChunkZero(chunkDataSize, chunkCount), chunkTailSize, publisherNwonly, includePublisherLabels, languageMask, scenarioCount, initialChunkCount, defaultScenarioId, scenarioLabels);
		}
		byte[] array = new byte[416];
		Span<byte> span = array.AsSpan();
		Encoding.ASCII.GetBytes("plgx").CopyTo(span);
		BinaryPrimitives.WriteUInt16LittleEndian(span[4..], 4096);
		BinaryPrimitives.WriteUInt16LittleEndian(span[6..], 0);
		BinaryPrimitives.WriteUInt16LittleEndian(span[8..], 1);
		BinaryPrimitives.WriteUInt16LittleEndian(span[10..], 1);
		BinaryPrimitives.WriteUInt16LittleEndian(span[12..], 0);
		BinaryPrimitives.WriteUInt16LittleEndian(span[14..], checked((ushort)scenarioCount));
		BinaryPrimitives.WriteUInt32LittleEndian(span[16..], 416u);
		BinaryPrimitives.WriteUInt16LittleEndian(span[20..], checked((ushort)defaultScenarioId));
		BinaryPrimitives.WriteUInt16LittleEndian(span[22..], 1);
		BinaryPrimitives.WriteUInt32LittleEndian(span[24..], 0u);
		span[30] = 133;
		span[32] = 2;
		span[36] = checked((byte)ProsperoPlayGoLanguages.DefaultLanguage(languageMask).Id);
		span[48] = 17;
		BinaryPrimitives.WriteUInt64LittleEndian(span[56..], languageMask);
		byte[] bytes = Encoding.ASCII.GetBytes(contentId);
		bytes.CopyTo(span[64..]);
		WritePtr(span, 192, 256u, 32u);
		WritePtr(span, 200, 288u, 8u);
		bool flag = publisherNwonly && !includePublisherLabels;
		WritePtr(span, 208, 304u, flag ? 1u : 9u);
		WritePtr(span, 216, 320u, 32u);
		WritePtr(span, 224, 352u, 32u);
		WritePtr(span, 232, 384u, 2u);
		WritePtr(span, 240, 400u, flag ? 1u : 12u);
		span[256] = 128;
		span[258] = 3;
		span[260] = 2;
		span[264] = 17;
		BinaryPrimitives.WriteUInt64LittleEndian(span[272..], languageMask);
		BinaryPrimitives.WriteUInt32LittleEndian(span[292..], 1u);
		if (!flag)
		{
			byte[] bytes2 = Encoding.ASCII.GetBytes("Chunk #0");
			bytes2.CopyTo(span[304..]);
		}
		BinaryPrimitives.WriteUInt64LittleEndian(span[320..], 0uL);
		BinaryPrimitives.WriteUInt64LittleEndian(span[328..], chunkDataSize);
		BinaryPrimitives.WriteUInt64LittleEndian(span[336..], chunkDataSize);
		BinaryPrimitives.WriteUInt64LittleEndian(span[344..], chunkTailSize);
		BinaryPrimitives.WriteUInt64LittleEndian(span[352..], 33uL);
		span[372] = 1;
		span[374] = 1;
		if (!flag)
		{
			byte[] bytes3 = Encoding.ASCII.GetBytes("Scenario #0");
			bytes3.CopyTo(span[400..]);
		}
		return array;
	}

	public static LanguageChunkLayout BuildLanguageChunkLayout(ulong totalSize, int chunkCount, ulong languageMask)
	{
		ProsperoPlayGoLanguages.Validate(languageMask);
		// ultrapack: up to 1000 chunks (was 255)
		if ((chunkCount < 1 || chunkCount > 1000) ? true : false)
		{
			throw new ArgumentOutOfRangeException("chunkCount");
		}
		ulong[] array = new ulong[chunkCount];
		ulong[] array2 = Enumerable.Repeat(languageMask, chunkCount).ToArray();
		array[0] = totalSize;
		if (chunkCount == 1 || totalSize == 0L)
		{
			return new LanguageChunkLayout(array, array2);
		}
		ProsperoPlayGoLanguages.Language[] array3 = ProsperoPlayGoLanguages.Supported.Where((ProsperoPlayGoLanguages.Language language) => (language.Mask & languageMask) != 0).ToArray();
		// ultrapack: every chunk after the first gets an extent, not only one per language (at most 31)
		int num = chunkCount - 1;
		if (num == 0 || totalSize <= (ulong)num)
		{
			return new LanguageChunkLayout(array, array2);
		}
		// ultrapack: every chunk keeps the package's whole language mask, as in official packages; a console
		// only installs a chunk that carries its own language. The round robin below then changes nothing.
		for (int num3 = 0; num3 < array3.Length; num3++)
		{
			array2[num3 % num + 1] |= array3[num3].Mask;
		}
		ulong num4 = Math.Min(1048576uL, totalSize / checked((ulong)num + 1));
		if (num4 >= 65536)
		{
			num4 -= num4 % 65536;
		}
		if (num4 == 0L)
		{
			num4 = 1uL;
		}
		ulong num5 = checked(num4 * (ulong)num);
		array[0] = totalSize - num5;
		for (int num6 = 1; num6 <= num; num6++)
		{
			array[num6] = num4;
		}
		return new LanguageChunkLayout(array, array2);
	}

	public static byte[] BuildMultiChunkDat(string contentId, IReadOnlyList<ulong> mainChunkSizes, ulong chunkTailSize, bool publisherNwonly = true, bool includePublisherLabels = true, ulong languageMask = ulong.MaxValue, int scenarioCount = 1, int initialChunkCount = 1, int defaultScenarioId = 0, IReadOnlyList<string>? scenarioLabels = null, IReadOnlyList<ulong>? chunkLanguageMasks = null, int? defaultLanguageId = null, IReadOnlyList<string>? sourceChunkLabels = null)
	{
		ProsperoPlayGoLanguages.Validate(languageMask);
		ArgumentException.ThrowIfNullOrEmpty(contentId, "contentId");
		ArgumentNullException.ThrowIfNull(mainChunkSizes, "mainChunkSizes");
		if (contentId.Length != 36)
		{
			throw new ArgumentException("Content id must be exactly 36 characters.", "contentId");
		}
		int count = mainChunkSizes.Count;
		// ultrapack: up to 1000 chunks (was 255)
		if ((count < 1 || count > 1000) ? true : false)
		{
			throw new ArgumentOutOfRangeException("mainChunkSizes", "PlayGo requires 1..1000 chunks.");
		}
		if ((scenarioCount < 1 || scenarioCount > 5) ? true : false)
		{
			throw new ArgumentOutOfRangeException("scenarioCount");
		}
		if (initialChunkCount < 1 || initialChunkCount > mainChunkSizes.Count)
		{
			throw new ArgumentOutOfRangeException("initialChunkCount");
		}
		if (defaultScenarioId < 0 || defaultScenarioId >= scenarioCount)
		{
			throw new ArgumentOutOfRangeException("defaultScenarioId");
		}
		if (scenarioLabels != null && scenarioLabels.Count != scenarioCount)
		{
			throw new ArgumentException("Scenario label count does not match scenarioCount.", "scenarioLabels");
		}
		if (chunkLanguageMasks != null && chunkLanguageMasks.Count != mainChunkSizes.Count)
		{
			throw new ArgumentException("Chunk language-mask count does not match the chunk count.", "chunkLanguageMasks");
		}
		if (chunkLanguageMasks != null && chunkLanguageMasks.Any((ulong mask) => mask == 0L || (mask & ~languageMask) != 0))
		{
			throw new ArgumentException("Every chunk language mask must be a non-empty subset of the header mask.", "chunkLanguageMasks");
		}
		int num = defaultLanguageId ?? ProsperoPlayGoLanguages.DefaultLanguage(languageMask).Id;
		bool flag = ((num < 0 || num > 63) ? true : false);
		if (flag || (languageMask & (ulong)(1L << 63 - num)) == 0L)
		{
			throw new ArgumentOutOfRangeException("defaultLanguageId");
		}
		int count2 = mainChunkSizes.Count;
		if (sourceChunkLabels != null && (sourceChunkLabels.Count != count2 || sourceChunkLabels.Any((string label) => label?.Contains('\0') ?? true)))
		{
			throw new ArgumentException("Invalid source chunk labels.", "sourceChunkLabels");
		}
		int[] array = new int[count2];
		int num2 = 0;
		for (int num3 = 0; num3 < count2; num3++)
		{
			array[num3] = ((mainChunkSizes[num3] == 0L) ? (-1) : num2++);
		}
		int num4 = num2 + 1;
		bool flag2 = publisherNwonly && !includePublisherLabels && sourceChunkLabels == null;
		string[] array2 = sourceChunkLabels?.ToArray() ?? (from index in Enumerable.Range(0, count2)
			select $"Chunk #{index}").ToArray();
		int[] array3 = new int[count2];
		int num5 = (flag2 ? 1 : 0);
		if (!flag2)
		{
			for (int num6 = 0; num6 < count2; num6++)
			{
				array3[num6] = num5;
				num5 = checked(num5 + Encoding.UTF8.GetByteCount(array2[num6]) + 1);
			}
		}
		int num7 = 256;
		int num8 = checked(count2 * 32);
		int num9 = num7 + num8;
		int num10 = checked(num4 * 4);
		int num11 = Align16(num9 + num10);
		int num12 = Align16(num11 + num5);
		int num13 = checked(num4 * 16);
		int num14 = num12 + num13;
		int num15 = checked(scenarioCount * 32);
		int num16 = num14 + num15;
		int num17 = checked(scenarioCount * count2 * 2);
		int num18 = Align16(num16 + num17);
		string[] array4 = scenarioLabels?.Select((string label, int index) => (string.IsNullOrWhiteSpace(label) || label.Contains('\0')) ? $"Scenario #{index}" : label.Trim()).ToArray() ?? (from i in Enumerable.Range(0, scenarioCount)
			select $"Scenario #{i}").ToArray();
		int num19 = (flag2 ? 1 : array4.Sum((string label) => Encoding.UTF8.GetByteCount(label) + 1));
		int num20 = Align16(num18 + num19);
		byte[] array5 = new byte[num20];
		Span<byte> span = array5;
		Encoding.ASCII.GetBytes("plgx").CopyTo(span);
		BinaryPrimitives.WriteUInt16LittleEndian(span[4..], 4096);
		BinaryPrimitives.WriteUInt16LittleEndian(span[8..], 1);
		BinaryPrimitives.WriteUInt16LittleEndian(span[10..], checked((ushort)count2));
		BinaryPrimitives.WriteUInt16LittleEndian(span[14..], checked((ushort)scenarioCount));
		BinaryPrimitives.WriteUInt32LittleEndian(span[16..], checked((uint)num20));
		BinaryPrimitives.WriteUInt16LittleEndian(span[20..], checked((ushort)defaultScenarioId));
		BinaryPrimitives.WriteUInt16LittleEndian(span[22..], 1);
		span[30] = 133;
		BinaryPrimitives.WriteUInt32LittleEndian(span[32..], checked((uint)num4));
		span[36] = checked((byte)num);
		span[48] = 17;
		BinaryPrimitives.WriteUInt64LittleEndian(span[56..], languageMask);
		byte[] bytes = Encoding.ASCII.GetBytes(contentId);
		bytes.CopyTo(span[64..]);
		int num21;
		checked
		{
			WritePtr(span, 192, (uint)num7, (uint)num8);
			WritePtr(span, 200, (uint)num9, (uint)num10);
			WritePtr(span, 208, (uint)num11, (uint)num5);
			WritePtr(span, 216, (uint)num12, (uint)num13);
			WritePtr(span, 224, (uint)num14, (uint)num15);
			WritePtr(span, 232, (uint)num16, (uint)num17);
			WritePtr(span, 240, (uint)num18, (uint)num19);
			num21 = 0;
		}
		for (int num22 = 0; num22 < count2; num22++)
		{
			int num23 = num7 + num22 * 32;
			span[num23] = 128;
			span[num23 + 2] = 3;
			count = num23 + 4;
			BinaryPrimitives.WriteUInt16LittleEndian(span[count..], checked((ushort)(((array[num22] >= 0) ? 1 : 0) + ((num22 == 0) ? 1 : 0))));
			span[num23 + 8] = 17;
			count = num23 + 16;
			BinaryPrimitives.WriteUInt64LittleEndian(span[count..], chunkLanguageMasks?[num22] ?? languageMask);
			count = num23 + 24;
			BinaryPrimitives.WriteUInt32LittleEndian(span[count..], checked((uint)num21));
			count = num23 + 28;
			BinaryPrimitives.WriteUInt32LittleEndian(span[count..], checked((uint)array3[num22]));
			int num24 = num9 + num21;
			if (array[num22] >= 0)
			{
				count = num24;
				BinaryPrimitives.WriteUInt32LittleEndian(span[count..], checked((uint)array[num22]));
				num21 += 4;
			}
			if (num22 == 0)
			{
				count = num9 + num21;
				BinaryPrimitives.WriteUInt32LittleEndian(span[count..], checked((uint)num2));
				num21 += 4;
			}
			if (!flag2)
			{
				byte[] bytes2 = Encoding.UTF8.GetBytes(array2[num22]);
				count = num11 + array3[num22];
				bytes2.CopyTo(span[count..]);
			}
		}
		ulong num25 = 0uL;
		for (int num26 = 0; num26 < count2; num26++)
		{
			if (array[num26] >= 0)
			{
				int num27 = num12 + array[num26] * 16;
				count = num27;
				BinaryPrimitives.WriteUInt64LittleEndian(span[count..], num25);
				count = num27 + 8;
				BinaryPrimitives.WriteUInt64LittleEndian(span[count..], mainChunkSizes[num26]);
				num25 = checked(num25 + mainChunkSizes[num26]);
			}
		}
		int num28 = num12 + num2 * 16;
		count = num28;
		BinaryPrimitives.WriteUInt64LittleEndian(span[count..], num25);
		count = num28 + 8;
		BinaryPrimitives.WriteUInt64LittleEndian(span[count..], chunkTailSize);
		int num29 = 0;
		for (int num30 = 0; num30 < scenarioCount; num30++)
		{
			int num31 = num14 + num30 * 32;
			count = num31;
			BinaryPrimitives.WriteUInt64LittleEndian(span[count..], 33uL);
			count = num31 + 20;
			BinaryPrimitives.WriteUInt16LittleEndian(span[count..], checked((ushort)initialChunkCount));
			count = num31 + 22;
			BinaryPrimitives.WriteUInt16LittleEndian(span[count..], checked((ushort)count2));
			count = num31 + 24;
			BinaryPrimitives.WriteUInt32LittleEndian(span[count..], checked((uint)(num30 * count2 * 2)));
			count = num31 + 28;
			BinaryPrimitives.WriteUInt32LittleEndian(span[count..], checked((uint)num29));
			for (int num32 = 0; num32 < count2; num32++)
			{
				count = num16 + (num30 * count2 + num32) * 2;
				BinaryPrimitives.WriteUInt16LittleEndian(span[count..], checked((ushort)num32));
			}
			if (!flag2)
			{
				int num33 = num29;
				Encoding uTF = Encoding.UTF8;
				ReadOnlySpan<char> chars = array4[num30];
				count = num18 + num29;
				num29 = num33 + (uTF.GetBytes(chars, span[count..]) + 1);
			}
		}
		return array5;
	}

	public static byte[] BuildFicm(uint fileCount)
	{
		if ((ulong)(16L + (long)fileCount) > (ulong)Array.MaxLength)
		{
			throw new ArgumentOutOfRangeException("fileCount", fileCount, "PlayGo FICM data exceeds the runtime array-allocation limit.");
		}
		byte[] array = new byte[16 + fileCount];
		Span<byte> span = array.AsSpan();
		BinaryPrimitives.WriteUInt32LittleEndian(span, 1u);
		BinaryPrimitives.WriteUInt32LittleEndian(span[8..], 16u);
		BinaryPrimitives.WriteUInt32LittleEndian(span[12..], fileCount);
		return array;
	}

	public static byte[] BuildHashTable(uint chunkCount)
	{
		byte[] array = CreateHashTable(chunkCount, "chunkCount");
		Span<byte> span = array.AsSpan();
		for (int i = 0; i < chunkCount; i++)
		{
			byte[] source = HashTableEntries[Math.Min(i, HashTableEntries.Length - 1)];
			int num = 56 + i * 8;
			source.CopyTo(span.Slice(num, span.Length - num));
		}
		return array;
	}

	public static byte[] BuildFicm(IReadOnlyList<byte> fileChunkIds)
	{
		ArgumentNullException.ThrowIfNull(fileChunkIds, "fileChunkIds");
		byte[] array = BuildFicm(checked((uint)fileChunkIds.Count * 2));
		for (int i = 0; i < fileChunkIds.Count; i++)
		{
			array[16 + i * 2] = fileChunkIds[i];
		}
		return array;
	}

	public static byte[] BuildAutomaticFileChunkIds(int fileCount, int chunkCount)
	{
		if (fileCount < 1)
		{
			throw new ArgumentOutOfRangeException("fileCount", "PlayGo requires at least one file.");
		}
		if ((chunkCount < 1 || chunkCount > 255) ? true : false)
		{
			throw new ArgumentOutOfRangeException("chunkCount", "PlayGo chunk count must be 1..255.");
		}
		byte[] array = new byte[fileCount];
		for (int i = 0; i < fileCount; i++)
		{
			checked
			{
				array[i] = (byte)Math.Min(chunkCount - 1, unchecked(checked(unchecked((long)i) * unchecked((long)chunkCount)) / fileCount));
			}
		}
		return array;
	}

	public static byte[] BuildHashTable(IReadOnlyList<string> innerPaths)
	{
		ArgumentNullException.ThrowIfNull(innerPaths, "innerPaths");
		uint count = checked((uint)innerPaths.Count);
		ulong[] array = new ulong[innerPaths.Count];
		for (int i = 0; i < innerPaths.Count; i++)
		{
			array[i] = ProsperoPs5FlatPathTable.HashPath(innerPaths[i]);
		}
		Array.Sort(array);
		byte[] array2 = CreateHashTable(count, "innerPaths");
		Span<byte> span = array2;
		for (int j = 0; j < array.Length; j++)
		{
			int num = 56 + j * 8;
			BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(num, span.Length - num), array[j]);
		}
		return array2;
	}

	private static byte[] CreateHashTable(uint count, string parameterName)
	{
		int hashTableSize = GetHashTableSize(count, parameterName);
		byte[] array = new byte[56 + hashTableSize];
		Span<byte> span = array;
		BinaryPrimitives.WriteUInt32LittleEndian(span, 1u);
		BinaryPrimitives.WriteUInt32LittleEndian(span[4..], 134217728u);
		BinaryPrimitives.WriteUInt32LittleEndian(span[8..], 56u);
		BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)hashTableSize);
		ReadOnlySpan<byte> readOnlySpan = "\u007fFLT"u8;
		readOnlySpan.CopyTo(span[24..]);
		BinaryPrimitives.WriteUInt32LittleEndian(span[36..], count);
		readOnlySpan = HashTablePrefix;
		readOnlySpan.CopyTo(span[40..]);
		return array;
	}

	private static int GetHashTableSize(uint entryCount, string parameterName)
	{
		ulong num = (ulong)entryCount * 8uL;
		ulong num2 = 56 + num;
		if (num > uint.MaxValue || num2 > (ulong)Array.MaxLength)
		{
			throw new ArgumentOutOfRangeException(parameterName, entryCount, "PlayGo FLT hash-table data exceeds the format or runtime allocation limit.");
		}
		return (int)num;
	}

	public static byte[]? GetRightSprx()
	{
		using Stream stream = typeof(ProsperoPlayGo).GetTypeInfo().Assembly.GetManifestResourceStream("LibProsperoPkg.PlayGo.Data.right.sprx");
		if (stream == null)
		{
			return null;
		}
		using MemoryStream memoryStream = new MemoryStream();
		stream.CopyTo(memoryStream);
		return memoryStream.ToArray();
	}

	private static void WritePtr(Span<byte> s, int at, uint offset, uint size)
	{
		int num = at;
		BinaryPrimitives.WriteUInt32LittleEndian(s[num..], offset);
		num = at + 4;
		BinaryPrimitives.WriteUInt32LittleEndian(s[num..], size);
	}

	private static ulong[] PlaceMainExtentInChunkZero(ulong size, int chunkCount)
	{
		ulong[] array = new ulong[chunkCount];
		array[0] = size;
		return array;
	}

	private static int Align16(int value)
	{
		return checked(value + 15) & -16;
	}

	public static (byte[] HashTable, byte[] Ficm) BuildFileMap(IReadOnlyList<string> paths, IReadOnlyList<byte> chunks)
	{
		ArgumentNullException.ThrowIfNull(paths, "paths");
		ArgumentNullException.ThrowIfNull(chunks, "chunks");
		if (paths.Count != chunks.Count)
		{
			throw new ArgumentException("File/chunk counts differ.");
		}
		if (chunks.Any((byte chunk) => chunk >= byte.MaxValue))
		{
			throw new ArgumentException("Invalid PlayGo file chunk ID.", "chunks");
		}
		(ulong, byte)[] array = paths.Select((string path, int index) => (Hash: ProsperoPs5FlatPathTable.HashPath(path), Chunk: chunks[index])).ToArray();
		Array.Sort(array, ((ulong Hash, byte Chunk) left, (ulong Hash, byte Chunk) right) => left.Hash.CompareTo(right.Hash));
		byte[] array2;
		byte[] array3;
		checked
		{
			array2 = CreateHashTable((uint)array.Length, "paths");
			array3 = BuildFicm((uint)array.Length * 2);
		}
		for (int num = 0; num < array.Length; num++)
		{
			if (num > 0 && array[num].Item1 == array[num - 1].Item1)
			{
				throw new ArgumentException("PlayGo file paths have duplicate hashes.", "paths");
			}
			BinaryPrimitives.WriteUInt64LittleEndian(array2.AsSpan(56 + num * 8), array[num].Item1);
			array3[16 + num * 2] = array[num].Item2;
		}
		return (HashTable: array2, Ficm: array3);
	}

	public static IReadOnlyList<ChunkExtent> BuildMappedExtents(ProsperoPs5InnerImageResult inner, IReadOnlyDictionary<uint, byte> afidChunks, ulong innerImageOffset, ulong packageImageSize)
	{
		ArgumentNullException.ThrowIfNull(inner, "inner");
		ArgumentNullException.ThrowIfNull(afidChunks, "afidChunks");
		if (inner.ImageLength < 0 || innerImageOffset % 65536 != 0L || packageImageSize % 65536 != 0L || innerImageOffset > packageImageSize || (ulong)inner.ImageLength > packageImageSize - innerImageOffset)
		{
			throw new ArgumentException("The inner PlayGo image must fit within a sector-aligned package image.");
		}
		List<(ulong Offset, byte Chunk, int Delta)> events = new List<(ulong, byte, int)>();
		(ulong Start, ulong End, byte Chunk)? pending = null;
		foreach (ProsperoPs5InnerPlacement placement in inner.Placements)
		{
			byte valueOrDefault = afidChunks.GetValueOrDefault(placement.Afid);
			IReadOnlyList<ProsperoInnerDataBlockChunk> compressionBlocks = placement.CompressionBlocks;
			if (compressionBlocks != null && compressionBlocks.Count > 0)
			{
				long num = placement.OnDiskOffset;
				foreach (ProsperoInnerDataBlockChunk item2 in compressionBlocks)
				{
					long num2 = ((item2.OnDiskOffset >= 0) ? item2.OnDiskOffset : num);
					AddRange(num2, item2.CompressedSize, valueOrDefault);
					num = checked(num2 + item2.CompressedSize);
				}
			}
			else
			{
				AddRange(placement.OnDiskOffset, placement.OnDiskSize, valueOrDefault);
			}
		}
		if (inner.CompressedMetadata.Length != 0)
		{
			AddRange(inner.BlockInfoOnDiskOffset, 256L, 0);
			AddRange(inner.MetadataOnDiskOffset, inner.CompressedMetadata.LongLength, 0);
		}
		FlushRange();
		events.Sort(((ulong Offset, byte Chunk, int Delta) left, (ulong Offset, byte Chunk, int Delta) right) => left.Offset.CompareTo(right.Offset));
		int[] array = new int[255];
		SortedSet<byte> active = new SortedSet<byte>();
		List<ChunkExtent> result = new List<ChunkExtent>();
		ulong cursor = 0uL;
		int num3 = 0;
		while (num3 < events.Count)
		{
			ulong item = events[num3].Offset;
			Append(item);
			while (num3 < events.Count && events[num3].Offset == item)
			{
				(ulong, byte, int) tuple = events[num3++];
				array[tuple.Item2] += tuple.Item3;
				if (array[tuple.Item2] == 0)
				{
					active.Remove(tuple.Item2);
				}
				else
				{
					active.Add(tuple.Item2);
				}
			}
		}
		Append(packageImageSize);
		return result;
		void AddRange(long offset, long size, byte chunk)
		{
			if (chunk >= byte.MaxValue)
			{
				throw new ArgumentException("Invalid PlayGo chunk ID.", "afidChunks");
			}
			if (offset < 0 || size < 0 || (ulong)(offset + size) > (ulong)inner.ImageLength)
			{
				throw new ArgumentException("Invalid inner PlayGo placement.", "inner");
			}
			if (size != 0L)
			{
				ulong num4 = checked(innerImageOffset + (ulong)offset) / 65536 * 65536;
				ulong num5 = checked(innerImageOffset + (ulong)offset + (ulong)size + 65536 - 1) / 65536 * 65536;
				if (num5 > packageImageSize)
				{
					throw new ArgumentException("PlayGo placement exceeds the package image.");
				}
				if (pending.HasValue)
				{
					(ulong, ulong, byte) valueOrDefault2 = pending.GetValueOrDefault();
					if (valueOrDefault2.Item3 == chunk && num4 <= valueOrDefault2.Item2 && num5 >= valueOrDefault2.Item1)
					{
						pending = (Math.Min(valueOrDefault2.Item1, num4), Math.Max(valueOrDefault2.Item2, num5), chunk);
						return;
					}
				}
				FlushRange();
				pending = (num4, num5, chunk);
			}
		}
		void Append(ulong end)
		{
			if (end <= cursor)
			{
				return;
			}
			if (result.Count > 0)
			{
				bool num4;
				if (active.Count != 0)
				{
					SortedSet<byte> sortedSet = active;
					List<ChunkExtent> list = result;
					num4 = sortedSet.SetEquals(list[list.Count - 1].Chunks);
				}
				else
				{
					List<ChunkExtent> list2 = result;
					if (list2[list2.Count - 1].Chunks.Count != 1)
					{
						goto IL_00e7;
					}
					List<ChunkExtent> list3 = result;
					num4 = list3[list3.Count - 1].Chunks[0] == 0;
				}
				if (num4)
				{
					List<ChunkExtent> list4 = result;
					int index = list4.Count - 1;
					List<ChunkExtent> list5 = result;
					List<ChunkExtent> list6 = result;
					list4[index] = list5[list5.Count - 1] with { Size = checked(list6[unchecked(list6.Count - 1)].Size + end - cursor) };
					goto IL_0125;
				}
			}
			goto IL_00e7;
			IL_00e7:
			result.Add(new ChunkExtent(cursor, end - cursor, (active.Count == 0) ? new byte[1] : active.ToArray()));
			goto IL_0125;
			IL_0125:
			cursor = end;
		}
		void FlushRange()
		{
			if (pending.HasValue)
			{
				(ulong, ulong, byte) valueOrDefault2 = pending.GetValueOrDefault();
				events.Add((valueOrDefault2.Item1, valueOrDefault2.Item3, 1));
				events.Add((valueOrDefault2.Item2, valueOrDefault2.Item3, -1));
				pending = null;
			}
		}
	}

	public static byte[] BuildMappedChunkDat(string contentId, SourceLayout layout, IReadOnlyList<ChunkExtent> extents, int scenarioCount, int defaultScenarioId, IReadOnlyList<string>? scenarioLabels, int defaultLanguageId)
	{
		if (extents.Count == 0)
		{
			throw new ArgumentException("PlayGo requires an image extent.", "extents");
		}
		ulong num = 0uL;
		List<uint>[] array = (from _ in Enumerable.Range(0, layout.Labels.Count)
			select new List<uint>()).ToArray();
		for (int num2 = 0; num2 < extents.Count; num2++)
		{
			ChunkExtent chunkExtent = extents[num2];
			if (chunkExtent.Offset != num || chunkExtent.Size == 0L || chunkExtent.Chunks.Count == 0)
			{
				throw new ArgumentException("PlayGo extents must cover the image without gaps or overlaps.");
			}
			num = checked(num + chunkExtent.Size);
			foreach (byte item in chunkExtent.Chunks.Distinct())
			{
				if (item >= array.Length)
				{
					throw new ArgumentException("Extent has an invalid chunk ID.");
				}
				array[item].Add((uint)num2);
			}
		}
		byte[] array2 = BuildMultiChunkDat(contentId, new ulong[layout.Labels.Count], num, publisherNwonly: true, includePublisherLabels: true, scenarioCount: scenarioCount, initialChunkCount: layout.Labels.Count, languageMask: layout.LanguageMask, defaultScenarioId: defaultScenarioId, scenarioLabels: scenarioLabels, chunkLanguageMasks: layout.LanguageMasks, defaultLanguageId: defaultLanguageId, sourceChunkLabels: layout.Labels);
		byte[][] array3 = new byte[7][];
		for (int num3 = 0; num3 < array3.Length; num3++)
		{
			int num4 = 192 + num3 * 8;
			checked
			{
				int start = (int)BinaryPrimitives.ReadUInt32LittleEndian(array2.AsSpan(num4));
				int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(array2.AsSpan(num4 + 4));
				array3[num3] = array2.AsSpan(start, length).ToArray();
			}
		}
		array3[1] = new byte[checked(array.Sum((List<uint> ids) => ids.Count) * 4)];
		int num5 = 0;
		for (int num6 = 0; num6 < array.Length; num6++)
		{
			if (array[num6].Count > 65535)
			{
				throw new ArgumentException($"PlayGo chunk {num6} has too many physical extent references.");
			}
			BinaryPrimitives.WriteUInt16LittleEndian(array3[0].AsSpan(num6 * 32 + 4), (ushort)array[num6].Count);
			BinaryPrimitives.WriteUInt32LittleEndian(array3[0].AsSpan(num6 * 32 + 24), (uint)num5);
			foreach (uint item2 in array[num6])
			{
				BinaryPrimitives.WriteUInt32LittleEndian(array3[1].AsSpan(num5), item2);
				num5 += 4;
			}
		}
		array3[3] = new byte[checked(extents.Count * 16)];
		for (int num7 = 0; num7 < extents.Count; num7++)
		{
			BinaryPrimitives.WriteUInt64LittleEndian(array3[3].AsSpan(num7 * 16), extents[num7].Offset);
			BinaryPrimitives.WriteUInt64LittleEndian(array3[3].AsSpan(num7 * 16 + 8), extents[num7].Size);
		}
		int num8 = 256;
		byte[][] array4 = array3;
		foreach (byte[] array5 in array4)
		{
			num8 = Align16(checked(num8 + array5.Length));
		}
		byte[] array6 = new byte[num8];
		array2.AsSpan(0, 256).CopyTo(array6);
		BinaryPrimitives.WriteUInt32LittleEndian(array6.AsSpan(16), (uint)num8);
		BinaryPrimitives.WriteUInt32LittleEndian(array6.AsSpan(32), (uint)extents.Count);
		int num10 = 256;
		for (int num11 = 0; num11 < array3.Length; num11++)
		{
			WritePtr(array6, 192 + num11 * 8, (uint)num10, (uint)array3[num11].Length);
			array3[num11].CopyTo(array6, num10);
			num10 = Align16(checked(num10 + array3[num11].Length));
		}
		return array6;
	}

	public static SourceLayout? ReadSourceLayout(string? chunkPath, string? hashPath, string? ficmPath)
	{
		if (chunkPath == null || hashPath == null || ficmPath == null)
		{
			return null;
		}
		Counts counts = ReadSourceCounts(chunkPath, null);
		using FileStream fileStream = File.OpenRead(hashPath);
		using FileStream fileStream2 = File.OpenRead(ficmPath);
		byte[] array = new byte[56];
		byte[] array2 = new byte[16];
		if (fileStream.Length < array.Length || fileStream2.Length < array2.Length)
		{
			throw new InvalidDataException("Source PlayGo FLT/FICM header is truncated.");
		}
		fileStream.ReadExactly(array);
		fileStream2.ReadExactly(array2);
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(36));
		if (BinaryPrimitives.ReadUInt32LittleEndian(array) != 1 || !array.AsSpan(24, 4).SequenceEqual("\u007fFLT"u8) || BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(8)) != 56 || BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(12)) != (long)num * 8L || fileStream.Length != 56 + (long)num * 8L)
		{
			throw new InvalidDataException("Source playgo-hash-table.dat has invalid offsets, size or version.");
		}
		if (BinaryPrimitives.ReadUInt32LittleEndian(array2) != 1 || BinaryPrimitives.ReadUInt32LittleEndian(array2.AsSpan(8)) != 16 || BinaryPrimitives.ReadUInt32LittleEndian(array2.AsSpan(12)) != (long)num * 2L || fileStream2.Length != 16 + (long)num * 2L)
		{
			throw new InvalidDataException("Source playgo-ficm.dat does not describe the FLT file count.");
		}
		ulong seed = BinaryPrimitives.ReadUInt64LittleEndian(array.AsSpan(40));
		ulong key = BinaryPrimitives.ReadUInt64LittleEndian(array.AsSpan(48));
		Dictionary<ulong, byte> dictionary = new Dictionary<ulong, byte>((int)Math.Min(num, 1048576u));
		byte[] array3 = new byte[65536];
		byte[] array4 = new byte[16384];
		ulong num2 = 0uL;
		bool flag = true;
		bool flag2 = false;
		int num4;
		for (uint num3 = 0u; num3 < num; num3 += (uint)num4)
		{
			num4 = (int)Math.Min(8192u, num - num3);
			fileStream.ReadExactly(array3.AsSpan(0, num4 * 8));
			fileStream2.ReadExactly(array4.AsSpan(0, num4 * 2));
			for (int i = 0; i < num4; i++)
			{
				ulong num5 = BinaryPrimitives.ReadUInt64LittleEndian(array3.AsSpan(i * 8));
				if (!flag && num5 <= num2)
				{
					throw new InvalidDataException("Source PlayGo hashes must be unique and strictly increasing.");
				}
				int num6 = BinaryPrimitives.ReadUInt16LittleEndian(array4.AsSpan(i * 2));
				if (num6 >= counts.ChunkCount)
				{
					throw new InvalidDataException("Source PlayGo FICM has an invalid chunk ID or reserved byte.");
				}
				dictionary.Add(num5, (byte)num6);
				flag2 |= num6 != 0;
				num2 = num5;
				flag = false;
			}
		}
		if (counts.ChunkCount > 1 && !flag2)
		{
			return null;
		}
		using FileStream fileStream3 = File.OpenRead(chunkPath);
		byte[] array5 = new byte[256];
		fileStream3.ReadExactly(array5);
		if (BinaryPrimitives.ReadUInt32LittleEndian(array5.AsSpan(16)) != fileStream3.Length || BinaryPrimitives.ReadUInt16LittleEndian(array5.AsSpan(10)) != counts.ChunkCount)
		{
			throw new InvalidDataException("Source PlayGo descriptor changed during reading.");
		}
		byte[] array6 = ReadSourceSection(fileStream3, array5, 192, (uint)(counts.ChunkCount * 32));
		byte[] array7 = ReadSourceSection(fileStream3, array5, 208);
		uint num7 = BinaryPrimitives.ReadUInt32LittleEndian(array5.AsSpan(192));
		uint num8 = BinaryPrimitives.ReadUInt32LittleEndian(array5.AsSpan(208));
		if (Math.Max(num7, num8) < Math.Min((ulong)num7 + (ulong)(uint)array6.Length, (ulong)num8 + (ulong)(uint)array7.Length))
		{
			throw new InvalidDataException("Source PlayGo attribute and label sections overlap.");
		}
		string[] array8 = new string[counts.ChunkCount];
		ulong[] array9 = new ulong[counts.ChunkCount];
		for (int j = 0; j < array8.Length; j++)
		{
			array9[j] = BinaryPrimitives.ReadUInt64LittleEndian(array6.AsSpan(j * 32 + 16));
			if ((array9[j] & 0xFFFFFFFE00000000uL) == 0L || (array9[j] != ulong.MaxValue && (array9[j] & 0x1FFFFFFFFL) != 0L))
			{
				throw new InvalidDataException($"Source PlayGo chunk {j} has unsupported languages.");
			}
			uint num9 = BinaryPrimitives.ReadUInt32LittleEndian(array6.AsSpan(j * 32 + 28));
			if (num9 >= (uint)array7.Length)
			{
				throw new InvalidDataException($"Source PlayGo chunk {j} label is out of bounds.");
			}
			int num10 = (int)num9;
			int num11 = Array.IndexOf(array7, (byte)0, num10);
			if (num11 < 0)
			{
				throw new InvalidDataException($"Source PlayGo chunk {j} label is unterminated.");
			}
			try
			{
				array8[j] = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(array7, num10, num11 - num10);
			}
			catch (DecoderFallbackException innerException)
			{
				throw new InvalidDataException("Source PlayGo label is not UTF-8.", innerException);
			}
			if (array8[j].Length == 0)
			{
				array8[j] = $"Chunk #{j}";
			}
		}
		return new SourceLayout(array8, array9, dictionary, seed, key);
	}

	private static byte[] ReadSourceSection(FileStream input, byte[] header, int pointer, uint? expectedSize = null)
	{
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(pointer));
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(pointer + 4));
		if (expectedSize.HasValue)
		{
			uint valueOrDefault = expectedSize.GetValueOrDefault();
			if (num2 != valueOrDefault)
			{
				throw new InvalidDataException("Source PlayGo chunk attribute count is invalid.");
			}
		}
		if (num < 256 || (ulong)((long)num + (long)num2) > (ulong)input.Length || num2 > Array.MaxLength)
		{
			throw new InvalidDataException("Source PlayGo section is out of bounds.");
		}
		input.Position = num;
		byte[] array = new byte[num2];
		input.ReadExactly(array);
		return array;
	}

	public static SourceLayout? ReadSourceLayout(Gp5Project project)
	{
		bool hasExplicitAssignments;
		return ReadSourceLayout(project, out hasExplicitAssignments);
	}

	internal static SourceLayout? ReadSourceLayout(Gp5Project project, out bool hasExplicitAssignments)
	{
		hasExplicitAssignments = false;
		Gp5ChunkInfo info = project.Volume.ChunkInfo;
		if (info == null)
		{
			return null;
		}
		int chunkCount = info.ChunkCount;
		if ((chunkCount < 1 || chunkCount > 255) ? true : false)
		{
			throw new InvalidDataException("GP5 PlayGo chunk count is out of range.");
		}
		Dictionary<string, byte> filePaths = new Dictionary<string, byte>(StringComparer.Ordinal);
		Dictionary<string, byte> directories = new Dictionary<string, byte>(StringComparer.Ordinal);
		bool explicitChunks = false;
		if (project.Layout == Gp5Layout.Flat)
		{
			AddFiles(project.Files, "");
			foreach (Gp5Dir folder in project.Folders)
			{
				AddDirectory(folder, "");
			}
		}
		else
		{
			foreach (Gp5Dir directory in project.RootDir.Directories)
			{
				AddDirectory(directory, "");
			}
			AddFiles(project.RootDir.Files, "");
		}
		hasExplicitAssignments = explicitChunks;
		if (!filePaths.Values.Any((byte id) => id != 0) && !directories.Values.Any((byte id) => id != 0) && (!explicitChunks || info.Chunks.Count == 0))
		{
			return null;
		}
		Dictionary<ulong, byte> dictionary = new Dictionary<ulong, byte>(filePaths.Count);
		foreach (KeyValuePair<string, byte> item in filePaths)
		{
			if (!dictionary.TryAdd(ProsperoPs5FlatPathTable.HashPath(item.Key), item.Value))
			{
				throw new InvalidDataException("GP5 PlayGo paths have duplicate hashes.");
			}
		}
		if (info.Chunks.Count != info.ChunkCount || !info.Chunks.Select((Gp5Chunk chunk) => chunk.Id).Order().SequenceEqual(Enumerable.Range(0, info.ChunkCount)))
		{
			throw new InvalidDataException("GP5 PlayGo chunk declarations must have unique contiguous IDs.");
		}
		Gp5Chunk[] source = info.Chunks.OrderBy((Gp5Chunk chunk) => chunk.Id).ToArray();
		ulong fallback = (string.IsNullOrWhiteSpace(info.ChunkSet.SupportedLanguages) ? ulong.MaxValue : ProsperoPlayGoLanguages.FromCodes(info.ChunkSet.SupportedLanguages.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
		return new SourceLayout(masks: source.Select((Gp5Chunk chunk) => (!string.IsNullOrWhiteSpace(chunk.Languages)) ? ProsperoPlayGoLanguages.FromCodes(chunk.Languages.Split(' ', StringSplitOptions.RemoveEmptyEntries)) : fallback).ToArray(), labels: source.Select((Gp5Chunk chunk) => string.IsNullOrEmpty(chunk.Label) ? $"Chunk #{chunk.Id}" : chunk.Label).ToArray(), files: dictionary, seed: 10577419142525243217uL, key: 701355796979237965uL, directories: directories);
		void AddDirectory(Gp5Dir directory, string prefix, int inheritedChunk = 0)
		{
			string path = NormalizeSourceDestination(prefix, directory.DestinationPath);
			if (!IsOmittedSourcePath(path))
			{
				explicitChunks |= directory.ChunkSpecified || directory.Chunk != 0;
				int num = ((directory.ChunkSpecified || directory.Chunk != 0) ? directory.Chunk : inheritedChunk);
				if (num < 0 || num >= info.ChunkCount)
				{
					throw new InvalidDataException("GP5 directory '" + directory.DestinationPath + "' has an invalid PlayGo chunk.");
				}
				if (path.Length != 0)
				{
					path += "/";
				}
				if (!directory.Virtual && path.Length != 0)
				{
					string[] array = filePaths.Keys.Where((string text) => text.StartsWith(path, StringComparison.Ordinal)).ToArray();
					foreach (string key in array)
					{
						filePaths.Remove(key);
					}
					array = directories.Keys.Where((string text) => text.StartsWith(path, StringComparison.Ordinal)).ToArray();
					foreach (string key2 in array)
					{
						directories.Remove(key2);
					}
				}
				if (!string.IsNullOrWhiteSpace(directory.SourcePath) || directory.ChunkSpecified || directory.Chunk != 0)
				{
					directories[path] = (byte)num;
				}
				foreach (Gp5Dir directory2 in directory.Directories)
				{
					AddDirectory(directory2, path, num);
				}
				AddFiles(directory.Files, path, num);
			}
		}
		void AddFiles(IEnumerable<Gp5File> inputs, string prefix, int inheritedChunk = 0)
		{
			foreach (Gp5File input in inputs)
			{
				string text = NormalizeSourceDestination(prefix, input.DestinationPath);
				if (!IsOmittedSourcePath(text))
				{
					explicitChunks |= input.ChunkSpecified || input.Chunk != 0;
					int num = ((input.ChunkSpecified || input.Chunk != 0) ? input.Chunk : inheritedChunk);
					if (num < 0 || num >= info.ChunkCount)
					{
						throw new InvalidDataException("GP5 file '" + input.DestinationPath + "' has an invalid PlayGo chunk.");
					}
					filePaths[text] = (byte)num;
				}
			}
		}
	}

	internal static string NormalizeSourceDestination(string prefix, string child)
	{
		string text = (string.IsNullOrWhiteSpace(prefix) ? "" : prefix.Replace('\\', '/').Trim('/'));
		string text2 = (string.IsNullOrWhiteSpace(child) ? "" : child.Replace('\\', '/').Trim('/'));
		string text3;
		if (text.Length != 0)
		{
			text3 = ((text2.Length == 0) ? text : (text + "/" + text2));
		}
		else
		{
			text3 = text2;
		}
		if (!text3.Contains("//", StringComparison.Ordinal))
		{
			return text3;
		}
		return string.Join('/', text3.Split('/', StringSplitOptions.RemoveEmptyEntries));
	}

	internal static bool IsOmittedSourcePath(string path)
	{
		// ultrapack: ampr_emu.index is game data, not a host artefact
		if (!path.Equals("decrypted", StringComparison.OrdinalIgnoreCase) && !path.StartsWith("decrypted/", StringComparison.OrdinalIgnoreCase) && !path.Equals("entitlements.txt", StringComparison.OrdinalIgnoreCase))
		{
			return path.Equals("entitlement_key.dat", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	public static byte[] UpdateScenarioChunkLanguages(byte[] data, ulong mask, string? preferredDefault)
	{
		JsonObject jsonObject = JsonNode.Parse(data).AsObject();
		ProsperoPlayGoLanguages.Language[] source = ProsperoPlayGoLanguages.Supported.Where((ProsperoPlayGoLanguages.Language language) => (language.Mask & mask) != 0).ToArray();
		string text = source.FirstOrDefault((ProsperoPlayGoLanguages.Language language) => string.Equals(language.Code, preferredDefault, StringComparison.OrdinalIgnoreCase))?.Code ?? ProsperoPlayGoLanguages.DefaultLanguage(mask).Code;
		jsonObject["chunkDefaultLanguage"] = text;
		jsonObject["chunkSupportedLanguages"] = new JsonArray(((IEnumerable<ProsperoPlayGoLanguages.Language>)source).Select((Func<ProsperoPlayGoLanguages.Language, JsonNode>)((ProsperoPlayGoLanguages.Language language) => JsonValue.Create(language.Code))).ToArray());
		return Encoding.UTF8.GetBytes(jsonObject.ToJsonString());
	}

	public static ProsperoPlayGoLayoutInfo ValidateLayout(ReadOnlySpan<byte> chunkData, ReadOnlySpan<byte> ficmData, ReadOnlySpan<byte> hashTableData, ReadOnlySpan<byte> scenarioJson, string? expectedContentId = null, ulong? expectedMountSize = null)
	{
		Counts counts = ReadChunkCounts(chunkData);
		int chunkCount = counts.ChunkCount;
		int scenarioCount = counts.ScenarioCount;
		if (BinaryPrimitives.ReadUInt16LittleEndian(chunkData[8..]) != 1)
		{
			throw Invalid("playgo-chunk.dat must describe exactly one image.");
		}
		int num = BinaryPrimitives.ReadUInt16LittleEndian(chunkData[20..]);
		if ((uint)num >= (uint)scenarioCount)
		{
			throw Invalid("The default PlayGo scenario id is outside the scenario table.");
		}
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(chunkData[32..]);
		if ((num2 > int.MaxValue || num2 == 0) ? true : false)
		{
			throw Invalid("The PlayGo extent count is invalid.");
		}
		int num3 = (int)num2;
		int num4 = BinaryPrimitives.ReadUInt16LittleEndian(chunkData[36..]);
		ulong num5 = BinaryPrimitives.ReadUInt64LittleEndian(chunkData[56..]);
		if (num5 == 0L || num4 > 63 || (num5 & (ulong)(1L << 63 - num4)) == 0L)
		{
			throw Invalid("The default PlayGo language is not present in the header language mask.");
		}
		ReadOnlySpan<byte> bytes = chunkData.Slice(64, 36);
		for (int i = 0; i < bytes.Length; i++)
		{
			byte b = bytes[i];
			if ((b < 32 || b > 126) ? true : false)
			{
				throw Invalid("The PlayGo content id is not printable ASCII.");
			}
		}
		string text = Encoding.ASCII.GetString(bytes);
		if (expectedContentId != null && !text.Equals(expectedContentId, StringComparison.Ordinal))
		{
			throw Invalid($"PlayGo content id '{text}' does not match CNT content id '{expectedContentId}'.");
		}
		LayoutSection layoutSection = ReadSection(chunkData, 192, "chunk attributes");
		LayoutSection layoutSection2 = ReadSection(chunkData, 200, "chunk extent references");
		LayoutSection layoutSection3 = ReadSection(chunkData, 208, "chunk labels");
		LayoutSection layoutSection4 = ReadSection(chunkData, 216, "extent attributes");
		LayoutSection layoutSection5 = ReadSection(chunkData, 224, "scenario attributes");
		LayoutSection layoutSection6 = ReadSection(chunkData, 232, "scenario chunk references");
		LayoutSection layoutSection7 = ReadSection(chunkData, 240, "scenario labels");
		LayoutSection[] array = (from section in new LayoutSection[7] { layoutSection, layoutSection2, layoutSection3, layoutSection4, layoutSection5, layoutSection6, layoutSection7 }
			where section.Size != 0
			orderby section.Offset
			select section).ToArray();
		for (int num6 = 1; num6 < array.Length; num6++)
		{
			if (array[num6].Offset < array[num6 - 1].End)
			{
				throw Invalid($"PlayGo sections '{array[num6 - 1].Name}' and '{array[num6].Name}' overlap.");
			}
		}
		RequireSize(layoutSection, (ulong)chunkCount * 32uL, "chunk attribute table");
		RequireSize(layoutSection4, (ulong)num3 * 16uL, "extent attribute table");
		RequireSize(layoutSection5, (ulong)scenarioCount * 32uL, "scenario attribute table");
		if ((layoutSection2.Size & 3) != 0)
		{
			throw Invalid("The chunk extent-reference table is not 32-bit aligned.");
		}
		if ((layoutSection6.Size & 1) != 0)
		{
			throw Invalid("The scenario chunk-reference table is not 16-bit aligned.");
		}
		for (int num7 = 0; num7 < chunkCount; num7++)
		{
			int num8 = layoutSection.Offset + num7 * 32;
			int num9 = num8 + 4;
			int num10 = BinaryPrimitives.ReadUInt16LittleEndian(chunkData[num9..]);
			num9 = num8 + 24;
			uint num11 = BinaryPrimitives.ReadUInt32LittleEndian(chunkData[num9..]);
			RequireRelativeRange(layoutSection2, num11, (ulong)num10 * 4uL, $"chunk {num7} extent-reference list");
			int num12 = checked(layoutSection2.Offset + (int)num11);
			for (int num13 = 0; num13 < num10; num13++)
			{
				num9 = num12 + num13 * 4;
				uint num14 = BinaryPrimitives.ReadUInt32LittleEndian(chunkData[num9..]);
				if (num14 >= num2)
				{
					throw Invalid($"Chunk {num7} references missing extent {num14}.");
				}
			}
			num9 = num8 + 16;
			ulong num15 = BinaryPrimitives.ReadUInt64LittleEndian(chunkData[num9..]);
			if (num15 == 0L || (num15 & ~num5) != 0L)
			{
				throw Invalid($"Chunk {num7} has an invalid language mask.");
			}
			num9 = num8 + 28;
			uint relativeOffset = BinaryPrimitives.ReadUInt32LittleEndian(chunkData[num9..]);
			RequireLabel(chunkData, layoutSection3, relativeOffset, $"chunk {num7}");
		}
		ulong num16 = 0uL;
		for (int num17 = 0; num17 < num3; num17++)
		{
			int num18 = layoutSection4.Offset + num17 * 16;
			int num9 = num18;
			ulong num19 = BinaryPrimitives.ReadUInt64LittleEndian(chunkData[num9..]);
			num9 = num18 + 8;
			ulong num20 = BinaryPrimitives.ReadUInt64LittleEndian(chunkData[num9..]);
			if (num19 != num16)
			{
				throw Invalid($"Extent {num17} starts at 0x{num19:X}; expected 0x{num16:X} " + "(gap, overlap, or unsorted extent).");
			}
			if ((ulong)(-1L - (long)num19) < num20)
			{
				throw Invalid($"Extent {num17} range overflows UInt64.");
			}
			num16 = num19 + num20;
		}
		if (expectedMountSize.HasValue)
		{
			ulong valueOrDefault = expectedMountSize.GetValueOrDefault();
			if (num16 != valueOrDefault)
			{
				throw Invalid($"PlayGo extents cover 0x{num16:X} bytes; the package image before CNT requires 0x{valueOrDefault:X}.");
			}
		}
		for (int num21 = 0; num21 < scenarioCount; num21++)
		{
			int num22 = layoutSection5.Offset + num21 * 32;
			int num9 = num22 + 20;
			int num23 = BinaryPrimitives.ReadUInt16LittleEndian(chunkData[num9..]);
			num9 = num22 + 22;
			int num24 = BinaryPrimitives.ReadUInt16LittleEndian(chunkData[num9..]);
			if (num24 < 1 || num24 > chunkCount || num23 > num24)
			{
				throw Invalid($"Scenario {num21} has invalid initial/total chunk counts.");
			}
			num9 = num22 + 24;
			uint num25 = BinaryPrimitives.ReadUInt32LittleEndian(chunkData[num9..]);
			RequireRelativeRange(layoutSection6, num25, (ulong)num24 * 2uL, $"scenario {num21} chunk list");
			int num26 = checked(layoutSection6.Offset + (int)num25);
			HashSet<ushort> hashSet = new HashSet<ushort>();
			for (int num27 = 0; num27 < num24; num27++)
			{
				num9 = num26 + num27 * 2;
				ushort num28 = BinaryPrimitives.ReadUInt16LittleEndian(chunkData[num9..]);
				if (num28 >= chunkCount)
				{
					throw Invalid($"Scenario {num21} references missing chunk {num28}.");
				}
				if (!hashSet.Add(num28))
				{
					throw Invalid($"Scenario {num21} references chunk {num28} more than once.");
				}
			}
			num9 = num22 + 28;
			uint relativeOffset2 = BinaryPrimitives.ReadUInt32LittleEndian(chunkData[num9..]);
			RequireLabel(chunkData, layoutSection7, relativeOffset2, $"scenario {num21}");
		}
		int num29 = ValidateFicm(ficmData, chunkCount);
		int num30 = ValidateHashTable(hashTableData);
		if ((long)num30 * 2L != (uint)num29 && (long)num30 * 2L + 1 != (uint)num29)
		{
			throw Invalid($"PlayGo FICM contains {num29} map bytes, but the FLT table contains {num30} file hashes.");
		}
		if (!scenarioJson.IsEmpty)
		{
			ValidateScenarioJson(scenarioJson, scenarioCount, num);
		}
		return new ProsperoPlayGoLayoutInfo(chunkCount, scenarioCount, num3, num16, num30);
	}

	private static int ValidateFicm(ReadOnlySpan<byte> data, int chunkCount)
	{
		if (data.Length < 16)
		{
			throw Invalid("playgo-ficm.dat is truncated.");
		}
		if (BinaryPrimitives.ReadUInt32LittleEndian(data) != 1)
		{
			throw Invalid("playgo-ficm.dat has an unsupported version.");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
		if (num != 16 || num2 > int.MaxValue || (long)num + (long)num2 != data.Length)
		{
			throw Invalid("playgo-ficm.dat has an invalid map range.");
		}
		int num3 = (int)num2;
		for (int i = 0; i < num3; i += 2)
		{
			if (data[16 + i] >= chunkCount)
			{
				throw Invalid($"FICM entry {i / 2} references a missing PlayGo chunk.");
			}
			if (i + 1 < num3 && data[16 + i + 1] != 0)
			{
				throw Invalid($"FICM entry {i / 2} has a non-zero reserved byte.");
			}
		}
		return num3;
	}

	private static int ValidateHashTable(ReadOnlySpan<byte> data)
	{
		if (data.Length < 56)
		{
			throw Invalid("playgo-hash-table.dat is truncated.");
		}
		if (BinaryPrimitives.ReadUInt32LittleEndian(data) != 1 || !data.Slice(24, 4).SequenceEqual("\u007fFLT"u8))
		{
			throw Invalid("playgo-hash-table.dat has an invalid header.");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
		uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(data[36..]);
		if (num != 56 || num3 > int.MaxValue || (long)num3 * 8L != num2 || (long)num + (long)num2 != data.Length)
		{
			throw Invalid("playgo-hash-table.dat has inconsistent table offsets, size, or count.");
		}
		return (int)num3;
	}

	private static void ValidateScenarioJson(ReadOnlySpan<byte> data, int scenarioCount, int descriptorDefaultScenario)
	{
		JsonDocument jsonDocument;
		try
		{
			jsonDocument = JsonDocument.Parse(data.ToArray());
		}
		catch (JsonException inner)
		{
			throw Invalid("playgo-scenario.json is not valid JSON.", inner);
		}
		using (jsonDocument)
		{
			JsonElement rootElement = jsonDocument.RootElement;
			if (rootElement.ValueKind != JsonValueKind.Object)
			{
				throw Invalid("playgo-scenario.json root must be an object.");
			}
			int num = RequiredInt(rootElement, "scenarioCount");
			int num2 = RequiredInt(rootElement, "scenarioDefaultId");
			if (num != scenarioCount)
			{
				throw Invalid("The scenario JSON count differs from playgo-chunk.dat.");
			}
			if (num2 != descriptorDefaultScenario)
			{
				throw Invalid("The scenario JSON default id differs from playgo-chunk.dat.");
			}
			if (!rootElement.TryGetProperty("scenarioDefaultLanguage", out var value) || value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
			{
				throw Invalid("playgo-scenario.json has no valid default language.");
			}
			string text = value.GetString();
			if (!rootElement.TryGetProperty("scenarios", out var value2) || value2.ValueKind != JsonValueKind.Array || value2.GetArrayLength() != scenarioCount)
			{
				throw Invalid("playgo-scenario.json has an invalid scenarios array.");
			}
			HashSet<int> hashSet = new HashSet<int>();
			bool flag = false;
			foreach (JsonElement item in value2.EnumerateArray())
			{
				if (item.ValueKind != JsonValueKind.Object)
				{
					throw Invalid("A PlayGo scenario JSON entry is not an object.");
				}
				int num3 = RequiredInt(item, "id");
				if ((uint)num3 >= (uint)scenarioCount || !hashSet.Add(num3))
				{
					throw Invalid($"Scenario JSON id {num3} is outside the table or duplicated.");
				}
				flag |= num3 == num2;
				if (!item.TryGetProperty("type", out var value3) || value3.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value3.GetString()))
				{
					throw Invalid($"Scenario JSON entry {num3} has no valid type.");
				}
				if (!item.TryGetProperty(text, out var value4) || value4.ValueKind != JsonValueKind.Object)
				{
					throw Invalid($"Scenario JSON entry {num3} has no '{text}' localization.");
				}
			}
			if (!flag)
			{
				throw Invalid("The default PlayGo scenario is missing from scenario JSON.");
			}
		}
	}

	private static int RequiredInt(JsonElement parent, string name)
	{
		if (!parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var value2))
		{
			throw Invalid("playgo-scenario.json property '" + name + "' must be an integer.");
		}
		return value2;
	}

	private static LayoutSection ReadSection(ReadOnlySpan<byte> data, int pointer, string name)
	{
		int num = pointer;
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(data[num..]);
		num = pointer + 4;
		uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(data[num..]);
		if (num2 > int.MaxValue || num3 > int.MaxValue)
		{
			throw Invalid("The PlayGo " + name + " section exceeds the supported address range.");
		}
		int num4 = (int)num2;
		int num5 = (int)num3;
		if ((num5 != 0 && num4 < 256) || num4 < 0 || num5 < 0 || num4 > data.Length || num5 > data.Length - num4)
		{
			throw Invalid("The PlayGo " + name + " section is outside playgo-chunk.dat.");
		}
		return new LayoutSection(name, num4, num5);
	}

	private static void RequireSize(LayoutSection section, ulong expected, string name)
	{
		if ((ulong)section.Size != expected)
		{
			throw Invalid($"The PlayGo {name} size is {section.Size}; expected {expected}.");
		}
	}

	private static void RequireRelativeRange(LayoutSection section, uint relativeOffset, ulong size, string name)
	{
		if (relativeOffset > (uint)section.Size || size > (ulong)(section.Size - relativeOffset))
		{
			throw Invalid($"The PlayGo {name} is outside the '{section.Name}' section.");
		}
	}

	private static void RequireLabel(ReadOnlySpan<byte> data, LayoutSection section, uint relativeOffset, string owner)
	{
		if (section.Size == 0)
		{
			if (relativeOffset != 0)
			{
				throw Invalid("The PlayGo " + owner + " label points into an empty label section.");
			}
			return;
		}
		if (relativeOffset >= (uint)section.Size)
		{
			throw Invalid("The PlayGo " + owner + " label offset is outside its section.");
		}
		if (checked(data.Slice(section.Offset + (int)relativeOffset, section.Size - (int)relativeOffset)).IndexOf((byte)0) >= 0)
		{
			return;
		}
		throw Invalid("The PlayGo " + owner + " label is not null-terminated.");
	}

	private static InvalidDataException Invalid(string message, Exception? inner = null)
	{
		return new InvalidDataException(message, inner);
	}
}
