// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace LibUltraPkg.Util;

public static class ProsperoSha3
{
	public sealed class Incremental : IDisposable
	{
		private readonly IncrementalHash? platform;

		private readonly OpenSslSha3.Context? openSsl;

		private readonly ManagedSha3? managed;

		private bool disposed;

		public Incremental()
		{
			OpenSslSha3.Context context;
			if (SHA3_256.IsSupported)
			{
				platform = IncrementalHash.CreateHash(HashAlgorithmName.SHA3_256);
			}
			else if (OpenSslSha3.TryCreateContext(out context))
			{
				openSsl = context;
			}
			else
			{
				managed = new ManagedSha3();
			}
		}

		public void AppendData(ReadOnlySpan<byte> data)
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			if (platform != null)
			{
				platform.AppendData(data);
			}
			else if (openSsl != null)
			{
				openSsl.AppendData(data);
			}
			else
			{
				managed.AppendData(data);
			}
		}

		public byte[] GetHashAndReset()
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			if (platform != null)
			{
				return platform.GetHashAndReset();
			}
			if (openSsl != null)
			{
				return openSsl.GetHashAndReset();
			}
			byte[] array = new byte[32];
			managed.GetHashAndReset(array);
			return array;
		}

		public int GetHashAndReset(Span<byte> destination)
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			if (destination.Length < 32)
			{
				throw new ArgumentException("Destination needs 32 bytes.", "destination");
			}
			if (platform != null)
			{
				if (!platform.TryGetHashAndReset(destination, out var bytesWritten) || bytesWritten != 32)
				{
					throw new CryptographicException("Platform SHA3-256 returned an invalid digest length.");
				}
				return bytesWritten;
			}
			if (openSsl != null)
			{
				return openSsl.GetHashAndReset(destination);
			}
			return managed.GetHashAndReset(destination);
		}

		public void Dispose()
		{
			if (!disposed)
			{
				disposed = true;
				platform?.Dispose();
				openSsl?.Dispose();
				GC.SuppressFinalize(this);
			}
		}
	}

	private static class OpenSslSha3
	{
		public sealed class Context : IDisposable
		{
			private readonly Api api;

			private nint handle;

			internal Context(Api api)
			{
				this.api = api;
				handle = api.ContextNew();
				if (handle == IntPtr.Zero)
				{
					throw new CryptographicException("OpenSSL EVP_MD_CTX_new failed.");
				}
				try
				{
					Initialize();
				}
				catch
				{
					Dispose();
					throw;
				}
			}

			~Context()
			{
				Release();
			}

			public unsafe void AppendData(ReadOnlySpan<byte> data)
			{
				ObjectDisposedException.ThrowIf(handle == IntPtr.Zero, this);
				if (data.IsEmpty)
				{
					return;
				}
				fixed (byte* data2 = data)
				{
					if (api.DigestUpdate(handle, data2, (nuint)data.Length) != 1)
					{
						throw new CryptographicException("OpenSSL EVP_DigestUpdate failed.");
					}
				}
			}

			public byte[] GetHashAndReset()
			{
				byte[] array = new byte[32];
				GetHashAndReset(array);
				return array;
			}

			public unsafe int GetHashAndReset(Span<byte> destination)
			{
				ObjectDisposedException.ThrowIf(handle == IntPtr.Zero, this);
				if (destination.Length < 32)
				{
					throw new ArgumentException("Destination needs 32 bytes.", "destination");
				}
				fixed (byte* digest = destination)
				{
					if (api.DigestFinal(handle, digest, out var length) != 1 || length != 32)
					{
						throw new CryptographicException($"OpenSSL EVP_DigestFinal_ex returned {length} bytes.");
					}
				}
				Initialize();
				return 32;
			}

			public void Dispose()
			{
				Release();
				GC.SuppressFinalize(this);
			}

			private void Initialize()
			{
				if (api.DigestInit(handle, api.Sha3_256(), IntPtr.Zero) != 1)
				{
					throw new CryptographicException("OpenSSL EVP_DigestInit_ex(SHA3-256) failed.");
				}
			}

			private void Release()
			{
				nint num = handle;
				handle = IntPtr.Zero;
				if (num != IntPtr.Zero)
				{
					api.ContextFree(num);
				}
			}
		}

		internal sealed class Api
		{
			[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
			internal delegate nint ContextNewDelegate();

			[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
			internal delegate void ContextFreeDelegate(nint context);

			[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
			internal delegate nint Sha3Delegate();

			[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
			internal delegate int DigestInitDelegate(nint context, nint digest, nint engine);

			[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
			internal unsafe delegate int DigestUpdateDelegate(nint context, byte* data, nuint length);

			[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
			internal unsafe delegate int DigestFinalDelegate(nint context, byte* digest, out uint length);

			private readonly nint library;

			internal readonly ContextNewDelegate ContextNew;

			internal readonly ContextFreeDelegate ContextFree;

			internal readonly Sha3Delegate Sha3_256;

			internal readonly DigestInitDelegate DigestInit;

			internal readonly DigestUpdateDelegate DigestUpdate;

			internal readonly DigestFinalDelegate DigestFinal;

			private Api(nint library)
			{
				this.library = library;
				ContextNew = Load<ContextNewDelegate>(library, "EVP_MD_CTX_new");
				ContextFree = Load<ContextFreeDelegate>(library, "EVP_MD_CTX_free");
				Sha3_256 = Load<Sha3Delegate>(library, "EVP_sha3_256");
				DigestInit = Load<DigestInitDelegate>(library, "EVP_DigestInit_ex");
				DigestUpdate = Load<DigestUpdateDelegate>(library, "EVP_DigestUpdate");
				DigestFinal = Load<DigestFinalDelegate>(library, "EVP_DigestFinal_ex");
			}

			internal static Api? TryLoad()
			{
				string[] array = LibraryCandidates();
				for (int i = 0; i < array.Length; i++)
				{
					if (!NativeLibrary.TryLoad(array[i], out var handle))
					{
						continue;
					}
					try
					{
						Api api = new Api(handle);
						using Context context = new Context(api);
						byte[] hashAndReset = context.GetHashAndReset();
						if (CryptographicOperations.FixedTimeEquals(right: Convert.FromHexString("A7FFC6F8BF1ED76651C14756A061D662F580FF4DE43B49FA82D80A4B80F8434A"), left: hashAndReset))
						{
							return api;
						}
					}
					catch (Exception ex) when ((ex is EntryPointNotFoundException || ex is CryptographicException || ex is ArgumentException) ? true : false)
					{
					}
					NativeLibrary.Free(handle);
				}
				return null;
			}

			private static T Load<T>(nint library, string name) where T : Delegate
			{
				return Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
			}

			private static string[] LibraryCandidates()
			{
				if (OperatingSystem.IsMacOS())
				{
					return new string[6] { "libcrypto.3.dylib", "/opt/homebrew/opt/openssl@3/lib/libcrypto.3.dylib", "/opt/homebrew/lib/libcrypto.3.dylib", "/usr/local/opt/openssl@3/lib/libcrypto.3.dylib", "/usr/local/lib/libcrypto.3.dylib", "libcrypto.dylib" };
				}
				if (OperatingSystem.IsLinux())
				{
					return new string[2] { "libcrypto.so.3", "libcrypto.so" };
				}
				if (OperatingSystem.IsWindows())
				{
					return new string[3] { "libcrypto-3-x64.dll", "libcrypto-3.dll", "libcrypto.dll" };
				}
				return Array.Empty<string>();
			}
		}

		private static readonly Api? Instance = Api.TryLoad();

		public static bool IsAvailable => Instance != null;

		public static bool TryCreateContext(out Context? context)
		{
			Api instance = Instance;
			if (instance == null)
			{
				context = null;
				return false;
			}
			context = new Context(instance);
			return true;
		}

		public static int HashData(ReadOnlySpan<byte> data, Span<byte> destination)
		{
			if (destination.Length < 32)
			{
				throw new ArgumentException("Destination needs 32 bytes.", "destination");
			}
			using Context context = new Context(Instance ?? throw new PlatformNotSupportedException("OpenSSL SHA3-256 is unavailable."));
			context.AppendData(data);
			return context.GetHashAndReset(destination);
		}
	}

	private sealed class ManagedSha3
	{
		private const int Rate = 136;

		private static readonly ulong[] RoundConstants = new ulong[24]
		{
			1uL, 32898uL, 9223372036854808714uL, 9223372039002292224uL, 32907uL, 2147483649uL, 9223372039002292353uL, 9223372036854808585uL, 138uL, 136uL,
			2147516425uL, 2147483658uL, 2147516555uL, 9223372036854775947uL, 9223372036854808713uL, 9223372036854808579uL, 9223372036854808578uL, 9223372036854775936uL, 32778uL, 9223372039002259466uL,
			9223372039002292353uL, 9223372036854808704uL, 2147483649uL, 9223372039002292232uL
		};

		private static readonly int[] Rotation = new int[25]
		{
			0, 1, 62, 28, 27, 36, 44, 6, 55, 20,
			3, 10, 43, 25, 39, 41, 45, 15, 21, 8,
			18, 2, 61, 56, 14
		};

		private readonly ulong[] lanes = new ulong[25];

		private readonly byte[] pending = new byte[136];

		private int pendingLength;

		private bool finalized;

		public void AppendData(ReadOnlySpan<byte> data)
		{
			if (finalized)
			{
				throw new InvalidOperationException("SHA3 state is finalized.");
			}
			if (pendingLength != 0)
			{
				int num = Math.Min(136 - pendingLength, data.Length);
				data.Slice(0, num).CopyTo(pending.AsSpan(pendingLength));
				pendingLength += num;
				int num2 = num;
				data = data[num2..];
				if (pendingLength == 136)
				{
					Absorb(pending);
					pendingLength = 0;
				}
			}
			while (data.Length >= 136)
			{
				Absorb(data.Slice(0, 136));
				data = data[136..];
			}
			data.CopyTo(pending);
			pendingLength = data.Length;
		}

		public byte[] GetHashAndReset()
		{
			byte[] array = new byte[32];
			GetHashAndReset(array);
			return array;
		}

		public int GetHashAndReset(Span<byte> destination)
		{
			if (destination.Length < 32)
			{
				throw new ArgumentException("Destination needs 32 bytes.", "destination");
			}
			if (finalized)
			{
				throw new InvalidOperationException("SHA3 state is finalized.");
			}
			finalized = true;
			pending.AsSpan(pendingLength).Clear();
			pending[pendingLength] ^= 6;
			pending[135] ^= 128;
			Absorb(pending);
			for (int i = 0; i < 4; i++)
			{
				int num = i * 8;
				BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(num, destination.Length - num), lanes[i]);
			}
			Array.Clear(lanes);
			Array.Clear(pending);
			pendingLength = 0;
			finalized = false;
			return 32;
		}

		private void Absorb(ReadOnlySpan<byte> block)
		{
			for (int i = 0; i < 17; i++)
			{
				ref ulong reference = ref lanes[i];
				ulong num = reference;
				int num2 = i * 8;
				reference = num ^ BinaryPrimitives.ReadUInt64LittleEndian(block.Slice(num2, block.Length - num2));
			}
			Permute(lanes);
		}

		public static void Permute(ulong[] a)
		{
			Span<ulong> span = stackalloc ulong[5];
			Span<ulong> span2 = stackalloc ulong[5];
			Span<ulong> span3 = stackalloc ulong[25];
			ulong[] roundConstants = RoundConstants;
			foreach (ulong num in roundConstants)
			{
				for (int j = 0; j < 5; j++)
				{
					span[j] = a[j] ^ a[j + 5] ^ a[j + 10] ^ a[j + 15] ^ a[j + 20];
				}
				for (int k = 0; k < 5; k++)
				{
					span2[k] = span[(k + 4) % 5] ^ BitOperations.RotateLeft(span[(k + 1) % 5], 1);
				}
				for (int l = 0; l < 5; l++)
				{
					for (int m = 0; m < 5; m++)
					{
						a[m + 5 * l] ^= span2[m];
					}
				}
				for (int n = 0; n < 5; n++)
				{
					for (int num2 = 0; num2 < 5; num2++)
					{
						span3[n + 5 * ((2 * num2 + 3 * n) % 5)] = BitOperations.RotateLeft(a[num2 + 5 * n], Rotation[num2 + 5 * n]);
					}
				}
				for (int num3 = 0; num3 < 5; num3++)
				{
					for (int num4 = 0; num4 < 5; num4++)
					{
						a[num4 + 5 * num3] = span3[num4 + 5 * num3] ^ (~span3[(num4 + 1) % 5 + 5 * num3] & span3[(num4 + 2) % 5 + 5 * num3]);
					}
				}
				a[0] ^= num;
			}
		}
	}

	public const int DigestSize = 32;

	public static bool IsSupported => true;

	public static string ImplementationName
	{
		get
		{
			if (!SHA3_256.IsSupported)
			{
				if (!OpenSslSha3.IsAvailable)
				{
					return "managed Keccak SHA3-256";
				}
				return "OpenSSL EVP SHA3-256";
			}
			return "System.Security.Cryptography SHA3-256";
		}
	}

	public static byte[] HashData(ReadOnlySpan<byte> data)
	{
		if (SHA3_256.IsSupported)
		{
			return SHA3_256.HashData(data);
		}
		if (OpenSslSha3.IsAvailable)
		{
			byte[] array = new byte[32];
			OpenSslSha3.HashData(data, array);
			return array;
		}
		ManagedSha3 managedSha = new ManagedSha3();
		managedSha.AppendData(data);
		return managedSha.GetHashAndReset();
	}

	public static int HashData(ReadOnlySpan<byte> data, Span<byte> destination)
	{
		if (destination.Length < 32)
		{
			throw new ArgumentException("Destination needs 32 bytes.", "destination");
		}
		if (SHA3_256.IsSupported)
		{
			return SHA3_256.HashData(data, destination);
		}
		if (OpenSslSha3.IsAvailable)
		{
			return OpenSslSha3.HashData(data, destination);
		}
		ManagedSha3 managedSha = new ManagedSha3();
		managedSha.AppendData(data);
		return managedSha.GetHashAndReset(destination);
	}

	public static void Shake128Data(ReadOnlySpan<byte> data, Span<byte> destination)
	{
		ulong[] array = new ulong[25];
		while (data.Length >= 168)
		{
			for (int i = 0; i < 21; i++)
			{
				ref ulong reference = ref array[i];
				ulong num = reference;
				int num2 = i * 8;
				reference = num ^ BinaryPrimitives.ReadUInt64LittleEndian(data[num2..]);
			}
			ManagedSha3.Permute(array);
			data = data[168..];
		}
		Span<byte> destination2 = stackalloc byte[168];
		destination2.Clear();
		data.CopyTo(destination2);
		destination2[data.Length] ^= 31;
		destination2[167] ^= 128;
		for (int j = 0; j < 21; j++)
		{
			ref ulong reference3 = ref array[j];
			ulong num3 = reference3;
			int num2 = j * 8;
			reference3 = num3 ^ BinaryPrimitives.ReadUInt64LittleEndian(destination2[num2..]);
		}
		ManagedSha3.Permute(array);
		Span<byte> destination3 = stackalloc byte[8];
		while (!destination.IsEmpty)
		{
			int num4 = Math.Min(168, destination.Length);
			int num5 = num4 / 8;
			int num2;
			for (int k = 0; k < num5; k++)
			{
				num2 = k * 8;
				BinaryPrimitives.WriteUInt64LittleEndian(destination[num2..], array[k]);
			}
			int num6 = num4 - num5 * 8;
			if (num6 != 0)
			{
				BinaryPrimitives.WriteUInt64LittleEndian(destination3, array[num5]);
				Span<byte> span = destination3.Slice(0, num6);
				num2 = num5 * 8;
				span.CopyTo(destination[num2..]);
			}
			num2 = num4;
			destination = destination[num2..];
			if (!destination.IsEmpty)
			{
				ManagedSha3.Permute(array);
			}
		}
	}

	public static byte[] HashData(Stream stream)
	{
		ArgumentNullException.ThrowIfNull(stream, "stream");
		using Incremental incremental = new Incremental();
		byte[] array = ArrayPool<byte>.Shared.Rent(1048576);
		try
		{
			int length;
			while ((length = stream.Read(array, 0, array.Length)) != 0)
			{
				incremental.AppendData(array.AsSpan(0, length));
			}
			return incremental.GetHashAndReset();
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(array);
		}
	}
}
