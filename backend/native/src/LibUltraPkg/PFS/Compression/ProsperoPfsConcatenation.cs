// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace LibUltraPkg.PFS.Compression;

public static class ProsperoPfsConcatenation
{
	private readonly record struct PieceBlock(long Offset, int Size);

	private sealed record PieceSource(int PieceIndex, Stream Stream, long BasePosition, byte[] Metadata, long DataOffset, PieceBlock[] Blocks);

	private struct PieceMetadata
	{
		public nint Buffer;

		public ulong BufferSize;
	}

	private struct WorkBuffer
	{
		public nint Pointer;

		public ulong Size;
	}

	private struct ConcatenateBlockArgs
	{
		public PieceMetadata SourcePieceMetadata;

		public ulong SourceBlockIndex;

		public nint SourceCompressedBlockData;

		public ulong SourceCompressedBlockSize;

		public nint DestinationMetadata;

		public ulong DestinationMetadataSize;

		public ulong DestinationBlockIndex;

		public WorkBuffer DestinationFinalizedBlockData;

		public nint DestinationFinalizedBlockSize;

		public nint CompressorContext;

		public WorkBuffer Workspace0;

		public WorkBuffer Workspace1;
	}

	private sealed class NativeApi : IDisposable
	{
		private readonly nint library;

		private readonly GetMetadataSizeDelegate getMetadataSize;

		private readonly MakeMetadataDelegate makeMetadata;

		private readonly ConcatenateBlockDelegate concatenateBlock;

		private readonly FinalizeMetadataDelegate finalizeMetadata;

		private readonly GetWorkspaceSizeDelegate getWorkspaceSize;

		private readonly CreateContextDelegate createContext;

		private readonly DestroyContextDelegate destroyContext;

		public string Path { get; }

		private NativeApi(nint library, string path)
		{
			this.library = library;
			Path = path;
			getMetadataSize = Export<GetMetadataSizeDelegate>("scePfsConcatenationGetMetaDataSize2");
			makeMetadata = Export<MakeMetadataDelegate>("scePfsConcatenationMakeMetaData2");
			concatenateBlock = Export<ConcatenateBlockDelegate>("scePfsConcatenationConcatenateBlock2");
			finalizeMetadata = Export<FinalizeMetadataDelegate>("scePfsConcatenationFinalizeMetaData2");
			getWorkspaceSize = Export<GetWorkspaceSizeDelegate>("scePfsGetWorkspaceSizeForAlgorithm");
			createContext = Export<CreateContextDelegate>("sceCompressionCreateContext");
			destroyContext = Export<DestroyContextDelegate>("sceCompressionDestroyContext");
		}

		public static NativeApi Load(string? explicitPath)
		{
			List<string> list = new List<string>();
			foreach (string item in CandidatePaths(explicitPath).Distinct(StringComparer.OrdinalIgnoreCase))
			{
				list.Add(item);
				if (!File.Exists(item))
				{
					continue;
				}
				try
				{
					nint handle = NativeLibrary.Load(item);
					try
					{
						return new NativeApi(handle, System.IO.Path.GetFullPath(item));
					}
					catch
					{
						NativeLibrary.Free(handle);
						throw;
					}
				}
				catch when (explicitPath == null)
				{
				}
			}
			throw new FileNotFoundException("libSceCompression.dll with the scePfsConcatenation*2 exports was not found. Place it next to the application, set LIBPROSPERO_COMPRESSION_DLL, or pass its path. Checked: " + string.Join(", ", list));
		}

		private static IEnumerable<string> CandidatePaths(string? explicitPath)
		{
			if (!string.IsNullOrWhiteSpace(explicitPath))
			{
				yield return explicitPath;
				yield break;
			}
			yield return System.IO.Path.Combine(AppContext.BaseDirectory, "libSceCompression.dll");
			string directoryName = System.IO.Path.GetDirectoryName(Environment.ProcessPath);
			if (!string.IsNullOrWhiteSpace(directoryName))
			{
				yield return System.IO.Path.Combine(directoryName, "libSceCompression.dll");
			}
			string environmentVariable = Environment.GetEnvironmentVariable("LIBPROSPERO_COMPRESSION_DLL");
			if (!string.IsNullOrWhiteSpace(environmentVariable))
			{
				yield return environmentVariable;
			}
			if (!Directory.Exists("C:\\SCE\\Prospero SDKs"))
			{
				yield break;
			}
			foreach (string item in from path in Directory.EnumerateDirectories("C:\\SCE\\Prospero SDKs")
				select (Path: path, Version: Version.TryParse(System.IO.Path.GetFileName(path), out Version result) ? result : new Version()) into item
				orderby item.Version descending
				select item.Path)
			{
				yield return System.IO.Path.Combine(item, "host_tools", "bin", "libSceCompression.dll");
			}
		}

		private T Export<T>(string name) where T : Delegate
		{
			return Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
		}

		public int GetMetadataSize(nint pieces, uint count, out ulong size)
		{
			return getMetadataSize(pieces, count, out size);
		}

		public int MakeMetadata(nint output, ulong size, nint pieces, uint count)
		{
			return makeMetadata(output, size, pieces, count);
		}

		public int ConcatenateBlock(ref ConcatenateBlockArgs args)
		{
			return concatenateBlock(ref args);
		}

		public int FinalizeMetadata(nint metadata, ulong size)
		{
			return finalizeMetadata(metadata, size);
		}

		public int GetWorkspaceSize(int algorithm, out ulong size)
		{
			return getWorkspaceSize(algorithm, out size);
		}

		public int CreateContext(out nint context, int algorithm, uint level, uint windowBits, uint memoryLevel)
		{
			return createContext(out context, algorithm, level, windowBits, memoryLevel);
		}

		public int DestroyContext(nint context)
		{
			return destroyContext(context);
		}

		public void Dispose()
		{
			NativeLibrary.Free(library);
		}
	}

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int GetMetadataSizeDelegate(nint pieces, uint count, out ulong metadataSize);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int MakeMetadataDelegate(nint output, ulong outputSize, nint pieces, uint count);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int ConcatenateBlockDelegate(ref ConcatenateBlockArgs args);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int FinalizeMetadataDelegate(nint metadata, ulong metadataSize);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int GetWorkspaceSizeDelegate(int algorithm, out ulong workspaceSize);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int CreateContextDelegate(out nint context, int algorithm, uint level, uint windowBits, uint memoryLevel);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int DestroyContextDelegate(nint context);

	private const uint Magic = 1129530960u;

	private const int HeaderSize = 72;

	private const int DirectoryEntrySize = 16;

	private const ushort BoundarySectionId = 3;

	private const ushort DataSectionId = 7;

	private const int KrakenAlgorithm = 2;

	private const uint KrakenWindowBits = 18u;

	private const uint DefaultKrakenLevel = 7u;

	private const int CannotConcatenateError = -3020;

	public static byte[] Concatenate(IReadOnlyList<ReadOnlyMemory<byte>> pieces, string? nativeLibraryPath = null)
	{
		ArgumentNullException.ThrowIfNull(pieces, "pieces");
		List<MemoryStream> list = new List<MemoryStream>(pieces.Count);
		try
		{
			foreach (ReadOnlyMemory<byte> piece in pieces)
			{
				list.Add(new MemoryStream(piece.ToArray(), writable: false));
			}
			using MemoryStream memoryStream = new MemoryStream();
			Concatenate(memoryStream, list, nativeLibraryPath);
			return memoryStream.ToArray();
		}
		finally
		{
			foreach (MemoryStream item in list)
			{
				item.Dispose();
			}
		}
	}

	public static ProsperoPfsConcatenationResult ConcatenateFiles(IReadOnlyList<string> piecePaths, string destinationPath, string? nativeLibraryPath = null)
	{
		ArgumentNullException.ThrowIfNull(piecePaths, "piecePaths");
		ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath, "destinationPath");
		List<FileStream> list = new List<FileStream>(piecePaths.Count);
		try
		{
			foreach (string piecePath in piecePaths)
			{
				list.Add(new FileStream(piecePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.SequentialScan));
			}
			using FileStream destination = new FileStream(destinationPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1048576, FileOptions.SequentialScan);
			return Concatenate(destination, list, nativeLibraryPath);
		}
		finally
		{
			foreach (FileStream item in list)
			{
				item.Dispose();
			}
		}
	}

	public static ProsperoPfsConcatenationResult Concatenate(Stream destination, IReadOnlyList<Stream> pieces, string? nativeLibraryPath = null)
	{
		ArgumentNullException.ThrowIfNull(destination, "destination");
		ArgumentNullException.ThrowIfNull(pieces, "pieces");
		if (!destination.CanWrite || !destination.CanSeek)
		{
			throw new ArgumentException("Destination must be seekable and writable.", "destination");
		}
		if (pieces.Count == 0)
		{
			throw new ArgumentException("At least one concatenatable PFSv3 piece is required.", "pieces");
		}
		PieceSource[] array = pieces.Select((Stream stream, int index) => ReadPiece(stream, index)).ToArray();
		using NativeApi nativeApi = NativeApi.Load(nativeLibraryPath);
		GCHandle[] array2 = new GCHandle[array.Length];
		nint num = IntPtr.Zero;
		GCHandle gCHandle = default;
		GCHandle gCHandle2 = default;
		GCHandle gCHandle3 = default;
		GCHandle gCHandle4 = default;
		nint num2 = IntPtr.Zero;
		nint context = IntPtr.Zero;
		try
		{
			int num3 = Marshal.SizeOf<PieceMetadata>();
			num = Marshal.AllocHGlobal(checked(num3 * array.Length));
			for (int num4 = 0; num4 < array.Length; num4++)
			{
				array2[num4] = GCHandle.Alloc(array[num4].Metadata, GCHandleType.Pinned);
				Marshal.StructureToPtr(new PieceMetadata
				{
					Buffer = array2[num4].AddrOfPinnedObject(),
					BufferSize = checked((ulong)array[num4].Metadata.Length)
				}, IntPtr.Add(num, num4 * num3), fDeleteOld: false);
			}
			checked
			{
				Check(nativeApi.GetMetadataSize(num, (uint)array.Length, out var size), "scePfsConcatenationGetMetaDataSize2");
				if (size > int.MaxValue)
				{
					throw new NotSupportedException($"Concatenated metadata is too large ({size:N0} bytes).");
				}
				byte[] array3 = new byte[(int)size];
				gCHandle = GCHandle.Alloc(array3, GCHandleType.Pinned);
				nint num5 = gCHandle.AddrOfPinnedObject();
				Check(nativeApi.MakeMetadata(num5, size, num, (uint)array.Length), "scePfsConcatenationMakeMetaData2");
				Check(nativeApi.GetWorkspaceSize(2, out var size2), "scePfsGetWorkspaceSizeForAlgorithm");
				if (size2 == 0L || size2 > int.MaxValue)
				{
					throw new InvalidDataException($"SDK returned invalid Kraken workspace size {size2}.");
				}
				int num6 = (int)size2;
				byte[] array4 = new byte[num6];
				byte[] value = new byte[num6];
				byte[] value2 = new byte[num6];
				gCHandle2 = GCHandle.Alloc(array4, GCHandleType.Pinned);
				gCHandle3 = GCHandle.Alloc(value, GCHandleType.Pinned);
				gCHandle4 = GCHandle.Alloc(value2, GCHandleType.Pinned);
				num2 = Marshal.AllocHGlobal(8);
				Check(nativeApi.CreateContext(out context, 2, 7u, 18u, 0u), "sceCompressionCreateContext");
				long position = destination.Position;
				destination.SetLength(position);
				destination.Position = position + (long)size;
				ulong num7 = 0uL;
				PieceSource[] array5 = array;
				foreach (PieceSource pieceSource in array5)
				{
					for (int num9 = 0; num9 < pieceSource.Blocks.Length; num9 = unchecked(num9 + 1))
					{
						PieceBlock pieceBlock = pieceSource.Blocks[num9];
						byte[] array6 = new byte[pieceBlock.Size];
						pieceSource.Stream.Position = pieceSource.BasePosition + pieceSource.DataOffset + pieceBlock.Offset;
						pieceSource.Stream.ReadExactly(array6);
						GCHandle gCHandle5 = GCHandle.Alloc(array6, GCHandleType.Pinned);
						try
						{
							Marshal.WriteInt64(num2, 0L);
							ConcatenateBlockArgs args = new ConcatenateBlockArgs
							{
								SourcePieceMetadata = new PieceMetadata
								{
									Buffer = array2[pieceSource.PieceIndex].AddrOfPinnedObject(),
									BufferSize = (ulong)pieceSource.Metadata.Length
								},
								SourceBlockIndex = (ulong)num9,
								SourceCompressedBlockData = gCHandle5.AddrOfPinnedObject(),
								SourceCompressedBlockSize = (ulong)array6.Length,
								DestinationMetadata = num5,
								DestinationMetadataSize = size,
								DestinationBlockIndex = unchecked(num7++),
								DestinationFinalizedBlockData = new WorkBuffer
								{
									Pointer = gCHandle2.AddrOfPinnedObject(),
									Size = size2
								},
								DestinationFinalizedBlockSize = num2,
								CompressorContext = context,
								Workspace0 = new WorkBuffer
								{
									Pointer = gCHandle3.AddrOfPinnedObject(),
									Size = size2
								},
								Workspace1 = new WorkBuffer
								{
									Pointer = gCHandle4.AddrOfPinnedObject(),
									Size = size2
								}
							};
							Check(nativeApi.ConcatenateBlock(ref args), $"scePfsConcatenationConcatenateBlock2(dstBlock={unchecked(num7 - 1)})");
							long num10 = Marshal.ReadInt64(num2);
							if (num10 < 0 || num10 > array4.Length)
							{
								throw new InvalidDataException($"SDK returned invalid finalized block size {num10}.");
							}
							destination.Write(array4, 0, (int)num10);
						}
						finally
						{
							gCHandle5.Free();
						}
					}
				}
				Check(nativeApi.FinalizeMetadata(num5, size), "scePfsConcatenationFinalizeMetaData2");
				long position2 = destination.Position;
				destination.Position = position;
				destination.Write(array3);
				destination.Position = position2;
				destination.SetLength(position2);
				return new ProsperoPfsConcatenationResult
				{
					PieceCount = array.Length,
					BlockCount = (long)num7,
					MetadataSize = (long)size,
					TotalSize = unchecked(position2 - position),
					NativeLibraryPath = nativeApi.Path
				};
			}
		}
		finally
		{
			if (context != IntPtr.Zero)
			{
				nativeApi.DestroyContext(context);
			}
			if (num2 != IntPtr.Zero)
			{
				Marshal.FreeHGlobal(num2);
			}
			if (gCHandle4.IsAllocated)
			{
				gCHandle4.Free();
			}
			if (gCHandle3.IsAllocated)
			{
				gCHandle3.Free();
			}
			if (gCHandle2.IsAllocated)
			{
				gCHandle2.Free();
			}
			if (gCHandle.IsAllocated)
			{
				gCHandle.Free();
			}
			if (num != IntPtr.Zero)
			{
				Marshal.FreeHGlobal(num);
			}
			GCHandle[] array7 = array2;
			for (int num8 = 0; num8 < array7.Length; num8++)
			{
				GCHandle gCHandle6 = array7[num8];
				if (gCHandle6.IsAllocated)
				{
					gCHandle6.Free();
				}
			}
		}
	}

	private static PieceSource ReadPiece(Stream stream, int pieceIndex)
	{
		ArgumentNullException.ThrowIfNull(stream, "stream");
		if (!stream.CanRead || !stream.CanSeek)
		{
			throw new ArgumentException($"PFS piece {pieceIndex} must be readable and seekable.", "stream");
		}
		long position = stream.Position;
		Span<byte> span = stackalloc byte[72];
		stream.ReadExactly(span);
		if (BinaryPrimitives.ReadUInt32LittleEndian(span) == 1129530960)
		{
			if (BinaryPrimitives.ReadUInt16LittleEndian(span[4..]) == 3)
			{
				int num = BinaryPrimitives.ReadUInt16LittleEndian(span[6..]);
				if ((num <= 0 || num > 64) ? true : false)
				{
					throw new InvalidDataException($"PFS piece {pieceIndex} has invalid section count {num}.");
				}
				byte[] array = new byte[checked(num * 16)];
				stream.ReadExactly(array);
				(long, long)? tuple = null;
				(long, long)? tuple2 = null;
				for (int i = 0; i < num; i++)
				{
					ReadOnlySpan<byte> source = array.AsSpan(i * 16, 16);
					ushort num2 = BinaryPrimitives.ReadUInt16LittleEndian(source);
					long item = ReadUInt48(source[2..]);
					long item2 = ReadUInt48(source[10..]);
					if (num2 == 3)
					{
						tuple = (item, item2);
					}
					if (num2 == 7)
					{
						tuple2 = (item, item2);
					}
				}
				if (!tuple.HasValue || !tuple2.HasValue || tuple2.Value.Item1 < 72 + array.Length || tuple2.Value.Item1 > int.MaxValue)
				{
					throw new InvalidDataException($"PFS piece {pieceIndex} has invalid block metadata.");
				}
				byte[] array2 = new byte[checked((int)tuple2.Value.Item1)];
				stream.Position = position;
				stream.ReadExactly(array2);
				var (num3, num4) = tuple.Value;
				if (num4 < 32 || num4 % 16 != 0L || num3 < 0 || num3 + num4 > array2.Length)
				{
					throw new InvalidDataException($"PFS piece {pieceIndex} has an invalid boundary section.");
				}
				checked
				{
					int num5 = (int)unchecked(num4 / 16) - 1;
					PieceBlock[] array3 = new PieceBlock[num5];
					for (int j = 0; j < num5; j = unchecked(j + 1))
					{
						int num6 = (int)num3 + j * 16;
						long num7 = (long)(BinaryPrimitives.ReadUInt64LittleEndian(array2.AsSpan(num6)) & 0xFFFFFFFFFFFL);
						long num8 = (long)(BinaryPrimitives.ReadUInt64LittleEndian(array2.AsSpan(num6 + 16)) & 0xFFFFFFFFFFFL);
						if (unchecked(num7 < 0 || num8 < num7 || num8 - num7 > int.MaxValue || num8 > tuple2.Value.Item2 || position + tuple2.Value.Item1 + num8 > stream.Length))
						{
							throw new InvalidDataException($"PFS piece {pieceIndex} block {j} is out of range.");
						}
						array3[j] = new PieceBlock(num7, (int)(num8 - num7));
					}
					return new PieceSource(pieceIndex, stream, position, array2, tuple2.Value.Item1, array3);
				}
			}
		}
		throw new InvalidDataException($"PFS piece {pieceIndex} is not a PFSv3 container.");
	}

	private static long ReadUInt48(ReadOnlySpan<byte> value)
	{
		return (long)(BinaryPrimitives.ReadUInt32LittleEndian(value) | ((ulong)BinaryPrimitives.ReadUInt16LittleEndian(value.Slice(4, value.Length - 4)) << 32));
	}

	private static void Check(int result, string operation)
	{
		string text;
		switch (result)
		{
		case 0:
			return;
		default:
			text = string.Empty;
			break;
		case -3020:
			text = " The source metadata was not created with SCE_PFS_CAN_CONCATENATE.";
			break;
		}
		string value = text;
		throw new InvalidDataException($"{operation} failed with SDK error {result}.{value}");
	}
}
