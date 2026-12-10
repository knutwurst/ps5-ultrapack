using System;
using System.Buffers.Binary;
using System.Numerics;

namespace LibProsperoPkg.PFS.Compression.Oodle;

internal static class KrakenOptimalCost
{
	internal sealed class CodeCosts
	{
		internal int LitMode;

		internal int LitSubMask;

		internal readonly int[] Lit = new int[256];

		internal readonly int[] Packet = new int[256];

		internal int OffsetAltModulo;

		internal readonly int[] OffsetBucket = new int[256];

		internal readonly int[] OffsetAlt = new int[256];

		internal readonly int[] Length = new int[256];
	}

	internal const int Alphabet = 256;

	private static readonly ushort[] Log2Mantissa = new ushort[65]
	{
		0, 183, 364, 541, 716, 889, 1059, 1227, 1392, 1555,
		1716, 1874, 2031, 2186, 2338, 2489, 2637, 2784, 2929, 3072,
		3214, 3354, 3492, 3629, 3764, 3897, 4029, 4160, 4289, 4417,
		4543, 4668, 4792, 4914, 5036, 5156, 5274, 5392, 5509, 5624,
		5738, 5851, 5963, 6074, 6184, 6293, 6401, 6508, 6614, 6719,
		6823, 6926, 7029, 7130, 7231, 7330, 7429, 7527, 7625, 7721,
		7817, 7912, 8006, 8099, 8192
	};

	internal static int BitLen(uint x)
	{
		return 32 - BitOperations.LeadingZeroCount(x);
	}

	internal static int Log2Fix(uint x)
	{
		int num = BitLen(x) - 1;
		uint num2 = x << ((32 - num) & 0x1F);
		int num3 = (int)(num2 >> 26);
		int num4 = Log2Mantissa[num3];
		ushort num5 = Log2Mantissa[num3 + 1];
		int num6 = (int)((num2 & 0x3FFFFFF) >> 10);
		int num7 = (num5 - num4) * num6 + 32768 >> 16;
		return (32 - num) * 8192 - num4 - num7;
	}

	internal static void HistoToCodeCost(ReadOnlySpan<int> histo, Span<int> cost, int bias, int threshold)
	{
		if (histo.Length < 256 || cost.Length < 256)
		{
			throw new ArgumentException("histo/cost must have length >= 256.");
		}
		int num = 0;
		for (int i = 0; i < 256; i++)
		{
			num += histo[i];
		}
		int num2 = num * 4 + 256;
		int num3 = Log2Fix((uint)num2);
		long num4 = 0L;
		for (int j = 0; j < 256; j++)
		{
			int num5 = histo[j] * 4 + 1;
			int num6 = (Log2Fix((uint)num5) - num3) * 32 >> 13;
			num4 += (long)num6 * (long)num5;
			cost[j] = num6 + bias;
		}
		if ((long)threshold * (long)num2 < num4)
		{
			int num7 = bias + 256;
			for (int k = 0; k < 256; k++)
			{
				cost[k] = num7;
			}
		}
	}

	internal static CodeCosts BuildFromPassinfo(ReadOnlySpan<int> passinfo, int litMode)
	{
		if (passinfo.Length < 1537)
		{
			throw new ArgumentException("passinfo must have length >= 0x601.");
		}
		CodeCosts codeCosts = new CodeCosts
		{
			LitMode = litMode,
			LitSubMask = ((litMode != 1) ? 255 : 0),
			OffsetAltModulo = passinfo[1024]
		};
		HistoToCodeCost(passinfo.Slice(1025, 256), codeCosts.OffsetBucket, 36, 255);
		if (passinfo[1024] > 1)
		{
			HistoToCodeCost(passinfo.Slice(1281, 256), codeCosts.OffsetAlt, 0, 255);
		}
		HistoToCodeCost(passinfo.Slice(512, 256), codeCosts.Packet, 18, 255);
		HistoToCodeCost(passinfo.Slice(768, 256), codeCosts.Length, 12, 255);
		HistoToCodeCost((litMode == 1) ? passinfo.Slice(0, 256) : passinfo.Slice(256, 256), codeCosts.Lit, 0, 255);
		return codeCosts;
	}

	internal static CodeCosts FromRawBlob(ReadOnlySpan<byte> blob)
	{
		if (blob.Length < 6152)
		{
			throw new ArgumentException("codecost blob must be >= 0x1808 bytes.");
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(4, 4));
		CodeCosts codeCosts = new CodeCosts
		{
			LitMode = ((num == 0) ? 1 : 0),
			LitSubMask = ((num != 0) ? 255 : 0),
			OffsetAltModulo = BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(2056, 4))
		};
		for (int i = 0; i < 256; i++)
		{
			codeCosts.Lit[i] = BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(8 + i * 4, 4));
			codeCosts.Packet[i] = BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(1032 + i * 4, 4));
			codeCosts.OffsetBucket[i] = BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(2060 + i * 4, 4));
			codeCosts.OffsetAlt[i] = BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(3084 + i * 4, 4));
			codeCosts.Length[i] = BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(4108 + i * 4, 4));
		}
		return codeCosts;
	}

	internal static int CostLiterals(ReadOnlySpan<byte> buf, int start, int lrl, int lo, CodeCosts cc)
	{
		if (lrl == 0)
		{
			return 0;
		}
		int litSubMask = cc.LitSubMask;
		int num = 0;
		for (int i = 0; i < lrl; i++)
		{
			int num2 = start + i;
			int num3 = ((litSubMask != 0) ? (buf[num2 - lo] & litSubMask) : 0);
			int num4 = (buf[num2] - num3) & 0xFF;
			num += cc.Lit[num4];
		}
		return num;
	}

	internal static int CostAddLiteral(ReadOnlySpan<byte> buf, int pos, int lo, CodeCosts cc)
	{
		int num = ((cc.LitSubMask != 0) ? (buf[pos - lo] & cc.LitSubMask) : 0);
		int num2 = (buf[pos] - num) & 0xFF;
		return cc.Lit[num2];
	}

	internal static int OffsetBucketByte(int dist, out int extraBits)
	{
		uint num = (uint)(dist + 248);
		int num2 = 31 - BitOperations.LeadingZeroCount(num) - 8;
		uint num3 = (uint)(((int)num - (1 << num2 + 8)) & 0xF);
		extraBits = num2 + 4;
		return (num2 << 4) | (int)num3;
	}

	internal static int CostOffset(int dist, CodeCosts cc)
	{
		int num = OffsetBucketByte(dist, out var extraBits);
		int num2 = cc.OffsetBucket[num] + extraBits * 32;
		if (dist > 8388359)
		{
			num2 += 12;
		}
		return num2;
	}

	internal static int VarBitsEliasGamma(int val)
	{
		return (BitLen((uint)(val + 1)) - 1) * 2 + 1;
	}

	internal static int CountBits(uint val, int nbits)
	{
		return VarBitsEliasGamma((int)(val >> nbits)) + nbits;
	}

	internal static int CostLen(CodeCosts cc, int v)
	{
		if (v < 255)
		{
			return cc.Length[v];
		}
		return cc.Length[255] + CountBits((uint)(v - 255), 6) * 32;
	}

	internal static int CostLoMatch(CodeCosts cc, int litField, int ml, int loi)
	{
		int num = ml - 17;
		if (num < 0)
		{
			return cc.Packet[litField + (ml - 2) * 4 + loi * 64];
		}
		return CostLen(cc, num) + cc.Packet[litField + 60 + loi * 64];
	}

	internal static int CostNormalMatch(CodeCosts cc, int litField, int ml)
	{
		int num = ml - 17;
		if (num < 0)
		{
			return cc.Packet[litField + (ml - 2) * 4 + 192];
		}
		return CostLen(cc, num) + cc.Packet[litField + 252];
	}
}
