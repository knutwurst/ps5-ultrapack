using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace LibProsperoPkg.Keys;

public static class ProsperoKeys
{
	private const string RsaPemResource = "LibProsperoPkg.Keys.Data.pkg_meta_rsa_key.pem";

	private const string PasscodeResource = "LibProsperoPkg.Keys.Data.passcode.bin";

	private const string MountImageResource = "LibProsperoPkg.Keys.Data.mount_image.bin";

	private const string TokenResource = "LibProsperoPkg.Keys.Data.token.hex";

	private static readonly Lazy<RSAParameters?> _metadataRsa = new Lazy<RSAParameters?>(LoadMetadataRsaParameters);

	private static readonly Lazy<byte[]?> _passcodeKey = new Lazy<byte[]>(() => TryLoadBytes("LibProsperoPkg.Keys.Data.passcode.bin"));

	private static readonly Lazy<byte[]?> _mountImageKey = new Lazy<byte[]>(() => TryLoadBytes("LibProsperoPkg.Keys.Data.mount_image.bin"));

	private static readonly Lazy<byte[]?> _tokenKey = new Lazy<byte[]>(() => TryLoadHex("LibProsperoPkg.Keys.Data.token.hex"));

	public static bool IsAvailable
	{
		get
		{
			if (_metadataRsa.Value.HasValue)
			{
				return IsPublisherRsaProfileAvailable;
			}
			return false;
		}
	}

	public static bool IsPublisherRsaProfileAvailable
	{
		get
		{
			byte[] value = _passcodeKey.Value;
			if (value != null && value.Length == 2688)
			{
				value = _mountImageKey.Value;
				if (value != null && value.Length == 384)
				{
					value = _tokenKey.Value;
					if (value != null)
					{
						return value.Length == 384;
					}
					return false;
				}
			}
			return false;
		}
	}

	public static ReadOnlySpan<byte> PasscodeKey => _passcodeKey.Value ?? throw new InvalidOperationException("The PS5 passcode key is unavailable.");

	public static ReadOnlySpan<byte> MountImageKey => _mountImageKey.Value ?? throw new InvalidOperationException("The PS5 mount-image key is unavailable.");

	public static ReadOnlySpan<byte> TokenKey => _tokenKey.Value ?? throw new InvalidOperationException("The PS5 token key is unavailable.");

	public static RSA CreateMetadataRsa()
	{
		RSAParameters parameters = _metadataRsa.Value ?? throw new InvalidOperationException("The PS5 PKG-metadata RSA-3072 key is unavailable.");
		RSA rSA = RSA.Create();
		rSA.ImportParameters(parameters);
		return rSA;
	}

	public static ReadOnlySpan<byte> GetPasscodeModulus(int index)
	{
		if ((uint)index >= 7u)
		{
			throw new ArgumentOutOfRangeException("index");
		}
		return PasscodeKey.Slice(index * 384, 384);
	}

	private static RSAParameters? LoadMetadataRsaParameters()
	{
		try
		{
			string text = LoadText("LibProsperoPkg.Keys.Data.pkg_meta_rsa_key.pem");
			if (text == null)
			{
				return null;
			}
			using RSA rSA = RSA.Create();
			rSA.ImportFromPem(text);
			return rSA.ExportParameters(includePrivateParameters: true);
		}
		catch
		{
			return null;
		}
	}

	private static string? LoadText(string resourceName)
	{
		using Stream stream = OpenResource(resourceName);
		if (stream == null)
		{
			return null;
		}
		using StreamReader streamReader = new StreamReader(stream);
		return streamReader.ReadToEnd();
	}

	private static byte[]? TryLoadBytes(string resourceName)
	{
		try
		{
			using Stream stream = OpenResource(resourceName);
			if (stream == null)
			{
				return null;
			}
			using MemoryStream memoryStream = new MemoryStream();
			stream.CopyTo(memoryStream);
			return memoryStream.ToArray();
		}
		catch
		{
			return null;
		}
	}

	private static byte[]? TryLoadHex(string resourceName)
	{
		try
		{
			string text = LoadText(resourceName);
			return (text == null) ? null : Convert.FromHexString(text.Trim());
		}
		catch
		{
			return null;
		}
	}

	private static Stream? OpenResource(string resourceName)
	{
		return typeof(ProsperoKeys).GetTypeInfo().Assembly.GetManifestResourceStream(resourceName);
	}
}
