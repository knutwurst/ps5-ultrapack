// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

namespace LibUltraPkg.PFS.Compression.Oodle;

internal static class ProsperoReducedKrakenEncoder
{
	private sealed class NativeScratchPool
	{
		private sealed class Session : IDisposable
		{
			private NativeScratchPool? owner;

			public Session(NativeScratchPool owner)
			{
				this.owner = owner;
			}

			public void Dispose()
			{
				Interlocked.Exchange(ref owner, null)?.EndSession();
			}
		}

		private readonly object sync = new object();

		private readonly Stack<nint> idle = new Stack<nint>();

		private int activeSessions;

		public int IdleCount
		{
			get
			{
				lock (sync)
				{
					return idle.Count;
				}
			}
		}

		public IDisposable BeginSession()
		{
			lock (sync)
			{
				activeSessions++;
			}
			return new Session(this);
		}

		public unsafe byte* Rent()
		{
			lock (sync)
			{
				if (idle.Count != 0)
				{
					return (byte*)idle.Pop();
				}
			}
			void* ptr = NativeMemory.Alloc(67108864u);
			if (ptr == null)
			{
				throw new OutOfMemoryException($"Unable to allocate the {64}-MiB native Kraken scratch buffer.");
			}
			return (byte*)ptr;
		}

		public unsafe void Return(byte* buffer)
		{
			bool flag;
			lock (sync)
			{
				flag = activeSessions == 0;
				if (!flag)
				{
					idle.Push((nint)buffer);
				}
			}
			if (flag)
			{
				NativeMemory.Free(buffer);
			}
		}

		private unsafe void EndSession()
		{
			nint[] array;
			lock (sync)
			{
				if (activeSessions <= 0)
				{
					throw new InvalidOperationException("Native Kraken scratch session accounting is inconsistent.");
				}
				activeSessions--;
				if (activeSessions != 0 || idle.Count == 0)
				{
					return;
				}
				array = idle.ToArray();
				idle.Clear();
			}
			nint[] array2 = array;
			for (int i = 0; i < array2.Length; i++)
			{
				NativeMemory.Free((void*)array2[i]);
			}
		}
	}

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private unsafe delegate long CompressDelegate(int codec, byte* source, long sourceSize, byte* destination, int level, byte* options, nint dictionaryBase, nint longRangeMatcher, byte* scratch, long scratchSize);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate nint GetDefaultOptionsDelegate();

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private unsafe delegate long ParseStreamDelegate(byte* descriptors, byte* packedOutput, ref long packedSize, ref uint descriptorCount, byte* source, long sourceSize, ulong decodedSize, uint flags);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private unsafe delegate long DecodeHeaderlessDelegate(byte* output, long outputSize, byte* source, long sourceSize, long positionSinceReset, int memcpy, int lzEnable, int subLiteralPhase, byte* decoderMemory, long decoderMemorySize);

	private sealed class Backend
	{
		private readonly nint library;

		private readonly CompressDelegate? compress;

		private readonly ParseStreamDelegate? parse;

		private readonly DecodeHeaderlessDelegate? decode;

		private readonly byte[]? defaultOptions;

		public bool Available
		{
			get
			{
				if (compress != null && parse != null)
				{
					return defaultOptions != null;
				}
				return false;
			}
		}

		public bool NativeDecodeAvailable => decode != null;

		public string Description { get; }

		private Backend(string description)
		{
			Description = description;
		}

		public Backend(nint library, string path, CompressDelegate compress, ParseStreamDelegate parse, DecodeHeaderlessDelegate decode, byte[] defaultOptions)
		{
			this.library = library;
			this.compress = compress;
			this.parse = parse;
			this.decode = decode;
			this.defaultOptions = defaultOptions;
			Description = path;
		}

		public static Backend Unavailable(string reason)
		{
			return new Backend(reason);
		}

		public unsafe EncodedBlock? Encode(ReadOnlySpan<byte> data, int level)
		{
			GC.KeepAlive(library);
			CompressDelegate compressDelegate = compress;
			ParseStreamDelegate parseStreamDelegate = parse;
			byte[] array = ArrayPool<byte>.Shared.Rent(data.Length + 65536);
			byte[] array2 = ArrayPool<byte>.Shared.Rent(data.Length + 4096);
			byte* ptr = ScratchBuffers.Rent();
			try
			{
				Span<byte> destination = stackalloc byte[88];
				defaultOptions.CopyTo(destination);
				BinaryPrimitives.WriteUInt32LittleEndian(destination[16..], 1u);
				BinaryPrimitives.WriteUInt32LittleEndian(destination[20..], 0u);
				BinaryPrimitives.WriteUInt32LittleEndian(destination[48..], 1u);
				long num;
				fixed (byte* source = data)
				{
					fixed (byte* destination2 = array)
					{
						fixed (byte* options = destination)
						{
							num = compressDelegate(8, source, data.Length, destination2, level, options, IntPtr.Zero, IntPtr.Zero, ptr, 67108864L);
						}
					}
				}
				if (num <= 8 || num >= data.Length || num > array.Length)
				{
					return null;
				}
				long packedSize = 0L;
				uint descriptorCount = 0u;
				long num2;
				fixed (byte* source2 = array)
				{
					num2 = parseStreamDelegate(null, null, ref packedSize, ref descriptorCount, source2, num, (ulong)data.Length, 0u);
				}
				int num3 = ((data.Length <= 131072) ? 1 : 2);
				if (num2 != 0L || descriptorCount != num3)
				{
					return null;
				}
				Span<byte> span = stackalloc byte[(num3 + 1) * 24];
				long packedSize2 = 0L;
				uint descriptorCount2 = 0u;
				fixed (byte* source3 = array)
				{
					fixed (byte* packedOutput = array2)
					{
						fixed (byte* descriptors = span)
						{
							num2 = parseStreamDelegate(descriptors, packedOutput, ref packedSize2, ref descriptorCount2, source3, num, (ulong)data.Length, 0u);
						}
					}
				}
				if (num2 != 0L || descriptorCount2 != descriptorCount || packedSize2 <= 0 || packedSize2 > data.Length || packedSize2 > array2.Length)
				{
					return null;
				}
				int num4 = 0;
				int num5 = 0;
				long num6 = 0L;
				for (int i = 0; i < num3; i++)
				{
					ulong num7 = BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(i * 24 + 16, 8));
					int num11;
					checked
					{
						int num8 = (int)(num7 & 0xFFFFFFFFu);
						uint num9 = (uint)(num7 >> 32);
						int num10 = Math.Min(131072, unchecked(data.Length - i * 131072));
						if (num8 <= 0 || num8 > num10)
						{
							return null;
						}
						num6 += num8;
						if (i == 0)
						{
							num5 = num8;
						}
						bool flag = ((num9 >> 7) & 1) != 0;
						bool flag2 = ((num9 >> 10) & 1) != 0;
						if (flag)
						{
							num11 = ((i == 0) ? 6 : 2) | (flag2 ? 1 : 0);
						}
						else
						{
							num11 = ((num8 == num10) ? 12 : 4);
						}
					}
					num4 |= num11 << i * 4;
				}
				if (num6 != packedSize2)
				{
					return null;
				}
				return new EncodedBlock(array2.AsSpan(0, checked((int)packedSize2)).ToArray(), num3 == 2, (num3 == 2) ? num5 : 0, num4);
			}
			finally
			{
				ArrayPool<byte>.Shared.Return(array);
				ArrayPool<byte>.Shared.Return(array2);
				ScratchBuffers.Return(ptr);
			}
		}

		public unsafe bool Decode(ReadOnlySpan<byte> payload, int boundaryFlags, int firstChunkCompressedSize, Span<byte> output)
		{
			GC.KeepAlive(library);
			int num = ((output.Length <= 131072) ? 1 : 2);
			int num2 = ((num == 1) ? payload.Length : firstChunkCompressedSize);
			if (num2 <= 0 || num2 > payload.Length || (num == 2 && num2 == payload.Length))
			{
				return false;
			}
			byte* ptr = ScratchBuffers.Rent();
			try
			{
				fixed (byte* ptr2 = payload)
				{
					fixed (byte* ptr3 = output)
					{
						int num3 = 0;
						int num4 = 0;
						for (int i = 0; i < num; i++)
						{
							int num5 = ((i == 0) ? num2 : (payload.Length - num3));
							int num6 = Math.Min(131072, output.Length - num4);
							int num7 = (boundaryFlags >> i * 4) & 0xF;
							byte* output2 = ptr3 + num4;
							long positionSinceReset = (((num7 & 4) == 0) ? num4 : 0);
							if (decode(output2, num6, ptr2 + num3, num5, positionSinceReset, ((num7 & 8) != 0) ? 1 : 0, ((num7 & 2) != 0) ? 1 : 0, ((num7 & 1) != 0) ? 1 : 0, ptr, 67108864L) != num6)
							{
								return false;
							}
							num3 += num5;
							num4 += num6;
						}
					}
				}
			}
			finally
			{
				ScratchBuffers.Return(ptr);
			}
			return true;
		}
	}

	private const int KrakenCodec = 8;

	private const int ChunkSize = 131072;

	private const int OptionsSize = 88;

	private const int ScratchSize = 67108864;

	private const int DescriptorSize = 24;

	private const string SupportedSha256 = "1468B2BEEDB8C9642D7A8FC7C5ED7E6CEC1CC5A548E6912846DDE57F87CAF2C5";

	private const int CompressRva = 4713424;

	private const int GetDefaultOptionsRva = 4715808;

	private const int ParseStreamRva = 4728272;

	private const int DecodeHeaderlessRva = 4841472;

	private static readonly Lazy<Backend> NativeBackend = new Lazy<Backend>(LoadBackend, isThreadSafe: true);

	private static readonly ConcurrentDictionary<string, Lazy<Backend>> ExplicitBackends = new ConcurrentDictionary<string, Lazy<Backend>>(StringComparer.OrdinalIgnoreCase);

	private static readonly NativeScratchPool ScratchBuffers = new NativeScratchPool();

	public static bool IsAvailable => NativeBackend.Value.Available;

	public static string AvailabilityDescription => NativeBackend.Value.Description;

	internal static int RetainedScratchBufferCountForTesting => ScratchBuffers.IdleCount;

	public static bool IsAvailableAt(string? libraryPath)
	{
		return GetBackend(libraryPath).Available;
	}

	public static string DescribeAvailability(string? libraryPath)
	{
		return GetBackend(libraryPath).Description;
	}

	internal static IDisposable BeginCompressionSession()
	{
		return ScratchBuffers.BeginSession();
	}

	public static EncodedBlock? EncodeBlock(ReadOnlySpan<byte> data, int compressionLevel)
	{
		return EncodeBlock(data, compressionLevel, null);
	}

	public static EncodedBlock? EncodeBlock(ReadOnlySpan<byte> data, int compressionLevel, string? libraryPath)
	{
		if ((compressionLevel < -4 || compressionLevel > 9) ? true : false)
		{
			throw new ArgumentOutOfRangeException("compressionLevel");
		}
		if (data.IsEmpty || data.Length > 262144)
		{
			return null;
		}
		Backend backend = GetBackend(libraryPath);
		if (!backend.Available)
		{
			return null;
		}
		return backend.Encode(data, compressionLevel);
	}

	internal static bool DecodeBlockForTesting(ReadOnlySpan<byte> payload, int boundaryFlags, int firstChunkCompressedSize, Span<byte> output, string? libraryPath = null)
	{
		if (output.IsEmpty || output.Length > 262144)
		{
			return false;
		}
		Backend backend = GetBackend(libraryPath);
		if (backend.Available && backend.NativeDecodeAvailable)
		{
			return backend.Decode(payload, boundaryFlags, firstChunkCompressedSize, output);
		}
		return false;
	}

	private static Backend GetBackend(string? libraryPath)
	{
		if (string.IsNullOrWhiteSpace(libraryPath))
		{
			return NativeBackend.Value;
		}
		string fullPath;
		try
		{
			fullPath = Path.GetFullPath(libraryPath.Trim());
		}
		catch (Exception ex)
		{
			return Backend.Unavailable("invalid Publishing Tools DLL path: " + ex.Message);
		}
		return ExplicitBackends.GetOrAdd(fullPath, (string path) => new Lazy<Backend>(() => LoadBackend(path), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
	}

	private static Backend LoadBackend()
	{
		return LoadBackend(null);
	}

	private static Backend LoadBackend(string? explicitPath)
	{
		if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
		{
			return Backend.Unavailable("the Reduced Oodle backend requires 64-bit Windows");
		}
		foreach (string item in CandidatePaths(explicitPath))
		{
			if (!File.Exists(item))
			{
				if (explicitPath != null)
				{
					return Backend.Unavailable("Publishing Tools DLL was not found at '" + item + "'");
				}
				continue;
			}
			string text;
			try
			{
				using FileStream source = new FileStream(item, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.SequentialScan);
				text = Convert.ToHexString(SHA256.HashData(source));
			}
			catch
			{
				continue;
			}
			if (!text.Equals("1468B2BEEDB8C9642D7A8FC7C5ED7E6CEC1CC5A548E6912846DDE57F87CAF2C5", StringComparison.OrdinalIgnoreCase))
			{
				if (explicitPath != null)
				{
					return Backend.Unavailable("Publishing Tools DLL at '" + item + "' has unsupported SHA-256 " + text);
				}
				continue;
			}
			try
			{
				nint num = NativeLibrary.Load(item);
				CompressDelegate delegateForFunctionPointer = Marshal.GetDelegateForFunctionPointer<CompressDelegate>(IntPtr.Add(num, 4713424));
				GetDefaultOptionsDelegate delegateForFunctionPointer2 = Marshal.GetDelegateForFunctionPointer<GetDefaultOptionsDelegate>(IntPtr.Add(num, 4715808));
				ParseStreamDelegate delegateForFunctionPointer3 = Marshal.GetDelegateForFunctionPointer<ParseStreamDelegate>(IntPtr.Add(num, 4728272));
				DecodeHeaderlessDelegate delegateForFunctionPointer4 = Marshal.GetDelegateForFunctionPointer<DecodeHeaderlessDelegate>(IntPtr.Add(num, 4841472));
				nint num2 = delegateForFunctionPointer2();
				if (num2 == IntPtr.Zero)
				{
					throw new InvalidDataException("Oodle returned no default compression options.");
				}
				byte[] array = new byte[88];
				Marshal.Copy(num2, array, 0, array.Length);
				return new Backend(num, item, delegateForFunctionPointer, delegateForFunctionPointer3, delegateForFunctionPointer4, array);
			}
			catch (Exception ex)
			{
				return Backend.Unavailable("failed to initialize the supported Publishing Tools DLL: " + ex.Message);
			}
		}
		return Backend.Unavailable("a supported libScePubTools.dll was not found; set LIBPROSPERO_PUBTOOLS_DLL to its path");
	}

	private static IEnumerable<string> CandidatePaths(string? explicitPath)
	{
		if (!string.IsNullOrWhiteSpace(explicitPath))
		{
			yield return explicitPath;
			yield break;
		}
		yield return Path.Combine(AppContext.BaseDirectory, "libScePubTools.dll");
		string directoryName = Path.GetDirectoryName(Environment.ProcessPath);
		if (!string.IsNullOrWhiteSpace(directoryName) && !directoryName.Equals(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
		{
			yield return Path.Combine(directoryName, "libScePubTools.dll");
		}
		string environmentVariable = Environment.GetEnvironmentVariable("LIBPROSPERO_PUBTOOLS_DLL");
		if (!string.IsNullOrWhiteSpace(environmentVariable))
		{
			yield return environmentVariable;
		}
		string environmentVariable2 = Environment.GetEnvironmentVariable("PHU_PUB_DLL");
		if (!string.IsNullOrWhiteSpace(environmentVariable2))
		{
			yield return environmentVariable2;
		}
		yield return "C:\\SCE\\Prospero\\Tools\\Publishing Tools\\bin\\libScePubTools.dll";
		string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
		if (!string.IsNullOrWhiteSpace(folderPath))
		{
			yield return Path.Combine(folderPath, "SCE", "Prospero", "Tools", "Publishing Tools", "bin", "libScePubTools.dll");
		}
	}
}
