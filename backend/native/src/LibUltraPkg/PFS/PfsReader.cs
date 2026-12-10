// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Threading;
using LibUltraPkg.PFS.Compression;
using LibUltraPkg.Util;

namespace LibUltraPkg.PFS;

public class PfsReader
{
	public abstract class Node
	{
		public Dir parent;

		public string name;

		public long offset;

		public long size;

		public long compressed_size;

		public uint ino;

		public string FullName
		{
			get
			{
				if (parent == null)
				{
					return name;
				}
				return parent.FullName + "/" + name;
			}
		}
	}

	public class Dir : Node
	{
		public List<Node> children = new List<Node>();

		public Node Get(string name)
		{
			return children.Where((Node x) => x.name == name).FirstOrDefault();
		}

		public Node GetPath(string name)
		{
			string[] array = name.Split('/');
			Node node = this;
			int num = 0;
			while (node != null && num < array.Length)
			{
				node = (node as Dir)?.Get(array[num]);
				num++;
			}
			if (num < array.Length)
			{
				return null;
			}
			return node;
		}

		public IEnumerable<File> GetAllFiles()
		{
			foreach (Node n in children)
			{
				if (n is File file)
				{
					yield return file;
				}
				if (!(n is Dir dir))
				{
					continue;
				}
				foreach (File allFile in dir.GetAllFiles())
				{
					yield return allFile;
				}
			}
		}
	}

	public class File : Node
	{
		public InodeFlags flags;

		public int blockSize;

		public int[] blocks;

		private IMemoryReader reader;

		public File(IMemoryReader r)
		{
			reader = r;
		}

		public IMemoryReader GetView()
		{
			if (blocks != null)
			{
				return new ChunkedMemoryReader(reader, blockSize, blocks);
			}
			return new MemoryAccessor(reader, offset);
		}

		public void Save(string path, bool decompress = false)
		{
			using FileStream destination = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
			CopyTo(destination, decompress);
		}

		public void Save(string path, bool decompress, CancellationToken cancellationToken, Action<long, long> progress)
		{
			using FileStream destination = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
			CopyTo(destination, decompress, cancellationToken, progress);
		}

		public void CopyTo(Stream destination, bool decompress = false)
		{
			CopyTo(destination, decompress, CancellationToken.None, null);
		}

		public void CopyTo(Stream destination, bool decompress, CancellationToken cancellationToken, Action<long, long> progress)
		{
			if (destination == null)
			{
				throw new ArgumentNullException("destination");
			}
			if (!destination.CanWrite)
			{
				throw new ArgumentException("Destination must be writable.", "destination");
			}
			byte[] array = new byte[blockSize];
			bool flag = flags.HasFlag(InodeFlags.compressed);
			long num = size;
			long num2 = 0L;
			IMemoryReader memoryReader = GetView();
			if (decompress & flag)
			{
				num = compressed_size;
				byte[] array2 = new byte[8];
				memoryReader.Read(0L, array2, 0, array2.Length);
				uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(array2);
				uint num4 = BinaryPrimitives.ReadUInt32LittleEndian(array2.AsSpan(4));
				if (num3 != 1129530960)
				{
					throw new InvalidDataException("Compressed PFS inode has no PFSC header.");
				}
				if (num4 == 2)
				{
					using StreamWrapper source = new StreamWrapper(memoryReader, size);
					long num5 = PprPfsKraken.Unpack(source, 0L, destination, cancellationToken, progress);
					if (num5 != compressed_size)
					{
						throw new InvalidDataException($"PFSC logical size is {num5:N0}, inode declares {compressed_size:N0} bytes.");
					}
					return;
				}
				memoryReader = new PFSCReader(memoryReader);
			}
			if (destination.CanSeek)
			{
				destination.SetLength(num);
			}
			long arg = num;
			while (num > 0)
			{
				cancellationToken.ThrowIfCancellationRequested();
				int num6 = (int)Math.Min(num, array.Length);
				memoryReader.Read(num2, array, 0, num6);
				destination.Write(array, 0, num6);
				num2 += num6;
				num -= num6;
				progress?.Invoke(num2, arg);
			}
		}

		public byte[] ReadAllBytes(bool decompress = false)
		{
			using MemoryStream memoryStream = new MemoryStream();
			CopyTo(memoryStream, decompress);
			return memoryStream.ToArray();
		}
	}

	private IMemoryReader reader;

	private PfsHeader hdr;

	private Inode[] dinodes;

	private Dir root;

	private Dir uroot;

	private byte[] sectorBuf;

	private Stream sectorStream;

	public PfsHeader Header => hdr;

	public PfsReader(MemoryMappedViewAccessor r, ulong pfs_flags = 0uL, byte[] ekpfs = null, byte[] tweak = null, byte[] data = null)
		: this(new MemoryMappedViewAccessor_(r), pfs_flags, ekpfs, tweak, data, 0L)
	{
	}

	public PfsReader(MemoryMappedViewAccessor r, long superblockOffset, bool encryptedDataAlreadyDecrypted = false, ulong pfs_flags = 0uL, byte[] ekpfs = null, byte[] tweak = null, byte[] data = null)
		: this(new MemoryMappedViewAccessor_(r), pfs_flags, ekpfs, tweak, data, superblockOffset, encryptedDataAlreadyDecrypted)
	{
	}

	public PfsReader(IMemoryReader r, ulong pfs_flags = 0uL, byte[] ekpfs = null, byte[] tweak = null, byte[] data = null, long superblockOffset = 0L, bool encryptedDataAlreadyDecrypted = false)
	{
		if (superblockOffset < 0)
		{
			throw new ArgumentOutOfRangeException("superblockOffset");
		}
		reader = r;
		byte[] array = new byte[1024];
		reader.Read(superblockOffset, array, 0, 1024);
		using (MemoryStream s = new MemoryStream(array))
		{
			hdr = PfsHeader.ReadFromStream(s);
		}
		bool flag = hdr.Mode.HasFlag(PfsMode.Is64Bit);
		Func<Stream, Inode> func;
		int num;
		if (hdr.Mode.HasFlag(PfsMode.PprDirectOffsets))
		{
			Inode[] array2 = new DinodePpr[hdr.DinodeCount];
			dinodes = array2;
			func = DinodePpr.ReadFromStream;
			num = 168;
		}
		else if (hdr.Mode.HasFlag(PfsMode.Signed))
		{
			if (flag)
			{
				Inode[] array2 = new DinodeS64[hdr.DinodeCount];
				dinodes = array2;
				func = DinodeS64.ReadFromStream;
				num = 784;
			}
			else
			{
				Inode[] array2 = new DinodeS32[hdr.DinodeCount];
				dinodes = array2;
				func = DinodeS32.ReadFromStream;
				num = 712;
			}
		}
		else
		{
			Inode[] array2 = new DinodeD32[hdr.DinodeCount];
			dinodes = array2;
			func = DinodeD32.ReadFromStream;
			num = 168;
		}
		if (hdr.Mode.HasFlag(PfsMode.Encrypted) && !encryptedDataAlreadyDecrypted)
		{
			uint startSector = hdr.BlockSize / 4096;
			if (ekpfs == null && (tweak == null || data == null))
			{
				throw new ArgumentException("PFS image is encrypted but no decryption key was provided");
			}
			if (ekpfs != null)
			{
				var (tweakKey, dataKey) = Crypto.PfsGenEncKey(ekpfs, hdr.Seed, (pfs_flags & 0x2000000000000000L) != 0);
				reader = new XtsDecryptReader(reader, dataKey, tweakKey, startSector);
			}
			else
			{
				reader = new XtsDecryptReader(reader, data, tweak, startSector);
			}
		}
		int num2 = 0;
		long num3 = hdr.BlockSize / num;
		sectorBuf = new byte[hdr.BlockSize];
		sectorStream = new MemoryStream(sectorBuf);
		long num4 = hdr.InodeBlockSig.StartBlock * hdr.BlockSize;
		for (int i = 0; i < hdr.DinodeBlockCount; i++)
		{
			long pos = num4 + hdr.BlockSize * i;
			reader.Read(pos, sectorBuf, 0, sectorBuf.Length);
			sectorStream.Position = 0L;
			for (int j = 0; j < num3; j++)
			{
				if (num2 >= hdr.DinodeCount)
				{
					break;
				}
				dinodes[num2++] = func(sectorStream);
			}
		}
		root = LoadDir(0u, null, "");
		uroot = root.Get("uroot") as Dir;
		if (uroot == null)
		{
			uroot = root;
		}
		else
		{
			uroot.name = "uroot";
		}
	}

	public File GetFile(string fullPath)
	{
		return uroot.GetPath(fullPath) as File;
	}

	public IEnumerable<File> GetAllFiles()
	{
		return uroot.GetAllFiles();
	}

	public Dir GetURoot()
	{
		return uroot;
	}

	public Dir GetSuperRoot()
	{
		return root;
	}

	private Dir LoadDir(uint dinode, Dir parent, string name)
	{
		Dir ret = new Dir
		{
			name = name,
			parent = parent
		};
		Inode inode = dinodes[dinode];
		List<Func<Dir>> list = new List<Func<Dir>>();
		bool flag = inode is DinodePpr;
		int num = (flag ? checked((int)Math.Max(1L, unchecked(checked(inode.Size + hdr.BlockSize - 1) / hdr.BlockSize))) : ((int)inode.Blocks));
		long num2 = (flag ? ((DinodePpr)inode).DataOffset : (inode.StartBlock * hdr.BlockSize));
		if (num < 1 || num2 < 0 || num2 / hdr.BlockSize > 100000000 || num > 100000000)
		{
			throw new Exception($"Inode {dinode} is corrupt. ");
		}
		for (int i = 0; i < num; i++)
		{
			long num3 = checked(num2 + i * hdr.BlockSize);
			long num4 = num3;
			reader.Read(num3, sectorBuf, 0, sectorBuf.Length);
			sectorStream.Position = 0L;
			while (num4 < num3 + hdr.BlockSize)
			{
				PfsDirent dirent = PfsDirent.ReadFromStream(sectorStream);
				if (dirent.EntSize == 0)
				{
					break;
				}
				switch (dirent.Type)
				{
				case DirentType.File:
					ret.children.Add(LoadFile(dirent.InodeNumber, ret, dirent.Name));
					break;
				case DirentType.Directory:
					list.Add(() => LoadDir(dirent.InodeNumber, ret, dirent.Name));
					break;
				}
				num4 += dirent.EntSize;
			}
		}
		foreach (Func<Dir> item in list)
		{
			ret.children.Add(item());
		}
		return ret;
	}

	private File LoadFile(uint dinode, Dir parent, string name)
	{
		int[] blocks = null;
		int outputIndex;
		int remainingBlocks;
		BufferedMemoryReader bufferedReader;
		int entriesPerBlock;
		if (dinodes[dinode].Blocks > 1)
		{
			if (!hdr.Mode.HasFlag(PfsMode.Signed))
			{
				blocks = null;
			}
			else
			{
				int num = checked((int)dinodes[dinode].Blocks);
				blocks = new int[num];
				outputIndex = 0;
				remainingBlocks = num;
				int num2 = Math.Min(remainingBlocks, dinodes[dinode].DirectBlocks.Count);
				for (int i = 0; i < num2; i++)
				{
					int num3 = dinodes[dinode].DirectBlocks[i];
					if (num3 < 0)
					{
						throw new InvalidDataException($"Signed inode {dinode} has an invalid direct block {num3} at db[{i}].");
					}
					blocks[outputIndex++] = num3;
				}
				bufferedReader = new BufferedMemoryReader(reader, 65536);
				remainingBlocks -= num2;
				IList<int> indirectBlocks;
				checked
				{
					entriesPerBlock = (int)unchecked(hdr.BlockSize / 36);
					indirectBlocks = dinodes[dinode].IndirectBlocks;
				}
				for (int j = 0; j < indirectBlocks.Count; j++)
				{
					if (remainingBlocks <= 0)
					{
						break;
					}
					ReadIndirectNode(indirectBlocks[j], j + 1);
				}
				if (remainingBlocks != 0)
				{
					throw new InvalidDataException($"Signed inode {dinode} is missing mappings for {remainingBlocks} data blocks.");
				}
				bool flag = true;
				for (int k = 1; k < blocks.Length; k++)
				{
					if (blocks[k - 1] + 1 != blocks[k])
					{
						flag = false;
						break;
					}
				}
				if (flag)
				{
					blocks = null;
				}
			}
		}
		return new File(reader)
		{
			name = name,
			parent = parent,
			offset = ((dinodes[dinode] is DinodePpr dinodePpr) ? dinodePpr.DataOffset : (dinodes[dinode].StartBlock * hdr.BlockSize)),
			size = dinodes[dinode].Size,
			compressed_size = dinodes[dinode].SizeCompressed,
			ino = dinode,
			blocks = blocks,
			flags = dinodes[dinode].Flags,
			blockSize = (int)hdr.BlockSize
		};
		void ReadIndirectNode(int mapBlock, int depth)
		{
			if (mapBlock <= 0)
			{
				throw new InvalidDataException($"Signed inode {dinode} has a missing depth-{depth} indirect map.");
			}
			long num4 = checked(mapBlock * hdr.BlockSize);
			for (int l = 0; l < entriesPerBlock; l++)
			{
				if (remainingBlocks <= 0)
				{
					break;
				}
				int value;
				checked
				{
					bufferedReader.Read<int>(num4 + unchecked((long)l) * 36L + 32, out value);
					if (value < 0)
					{
						throw new InvalidDataException($"Signed inode {dinode} has a negative indirect block pointer.");
					}
				}
				if (depth == 1)
				{
					blocks[outputIndex++] = value;
					remainingBlocks--;
				}
				else
				{
					ReadIndirectNode(value, depth - 1);
				}
			}
		}
	}
}
