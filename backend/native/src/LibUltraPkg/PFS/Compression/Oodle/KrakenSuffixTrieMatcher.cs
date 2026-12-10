// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers;

namespace LibUltraPkg.PFS.Compression.Oodle;

internal ref struct KrakenSuffixTrieMatcher
{
	public const int PairsPerPosition = 4;

	public const int IntsPerPosition = 8;

	private const int FirstBytes = 2;

	private const int HashBits = 16;

	private const int HashMask = 65535;

	private const int AncestorWalkLimit = 16;

	private const int MinAncestorLength = 3;

	private readonly ReadOnlySpan<byte> _data;

	private readonly int _sizePlus1;

	private int[] _hash;

	private int[] _nodeStorage;

	private bool _disposed;

	private readonly Span<int> _nodePos;

	private readonly Span<int> _nodeParent;

	private readonly Span<int> _nodeFollow;

	private readonly Span<int> _nodeDepth;

	private readonly Span<int> _childStart;

	private readonly Span<int> _childCount;

	private readonly Span<int> _childCapacity;

	private byte[] _childChar;

	private int[] _childNode;

	private int _childUsed;

	private int _pos = 1;

	private int _nextNode = 1;

	private int _lastMl;

	private int _cur;

	private int _nodeToUpdateFollow;

	private int _maxmlOffs;

	public KrakenSuffixTrieMatcher(ReadOnlySpan<byte> data)
	{
		this = default;
		_data = data;
		checked
		{
			_sizePlus1 = data.Length + 1;
			_pos = (_nextNode = 1);
			_hash = (_nodeStorage = (_childNode = Array.Empty<int>()));
			_childChar = Array.Empty<byte>();
			try
			{
				_hash = ArrayPool<int>.Shared.Rent(65536);
				_hash.AsSpan(0, 65536).Clear();
				int num = data.Length + 2;
				_nodeStorage = ArrayPool<int>.Shared.Rent(num * 7);
				_nodePos = _nodeStorage.AsSpan(0, num);
				_nodeParent = _nodeStorage.AsSpan(num, num);
				unchecked
				{
					_nodeFollow = _nodeStorage.AsSpan(num * 2, num);
					_nodeDepth = _nodeStorage.AsSpan(num * 3, num);
					_childStart = _nodeStorage.AsSpan(num * 4, num);
					_childCount = _nodeStorage.AsSpan(num * 5, num);
					_childCapacity = _nodeStorage.AsSpan(num * 6, num);
					for (int i = 0; i < 7; i++)
					{
						_nodeStorage[i * num] = 0;
					}
				}
				int minimumLength = ((data.Length < 64) ? 256 : (data.Length * 2));
				_childChar = ArrayPool<byte>.Shared.Rent(minimumLength);
				_childNode = ArrayPool<int>.Shared.Rent(minimumLength);
			}
			catch
			{
				Dispose();
				throw;
			}
		}
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			if (_hash.Length != 0)
			{
				ArrayPool<int>.Shared.Return(_hash);
			}
			if (_nodeStorage.Length != 0)
			{
				ArrayPool<int>.Shared.Return(_nodeStorage);
			}
			if (_childChar.Length != 0)
			{
				ArrayPool<byte>.Shared.Return(_childChar);
			}
			if (_childNode.Length != 0)
			{
				ArrayPool<int>.Shared.Return(_childNode);
			}
		}
	}

	public void Run(int[] matches)
	{
		ObjectDisposedException.ThrowIf(_disposed, typeof(KrakenSuffixTrieMatcher));
		ArgumentNullException.ThrowIfNull(matches, "matches");
		if (matches.Length < checked(_data.Length * 8))
		{
			throw new ArgumentException("Match table is too small.", "matches");
		}
		int length = _data.Length;
		int pos = _pos;
		int num = Math.Min(_pos + length, _sizePlus1 - 4);
		int num2 = Math.Min(_pos + length, _sizePlus1);
		while (_pos < num)
		{
			if (_maxmlOffs != 0)
			{
				FillTerminated(matches, pos, num);
				break;
			}
			int pos2 = _pos;
			int num3 = _sizePlus1 - pos2;
			int num4 = ((_lastMl > 1) ? (_lastMl - 1) : 0);
			int num5 = 0;
			int num6 = 0;
			int num7 = 0;
			int followLimit = ((_nodeToUpdateFollow == 0) ? int.MaxValue : ((_nodeFollow[_nodeToUpdateFollow] != 0) ? _nodeDepth[_nodeFollow[_nodeToUpdateFollow]] : 0));
			int num8;
			int num9;
			int num10;
			if (_cur < 1)
			{
				num8 = (_data[pos2 - 1] | (_data[pos2] << 8)) & 0xFFFF;
				num9 = _hash[num8];
				if (num9 == 0)
				{
					_hash[num8] = -pos2;
					_lastMl = 0;
					_cur = 0;
					matches[(pos2 - pos) * 8] = 0;
					_pos = pos2 + 1;
					continue;
				}
				num10 = 2;
				if (num9 < 0)
				{
					_hash[num8] = _nextNode;
					goto IL_03d9;
				}
				int num11 = _nodeDepth[num9];
				if (num10 < num4)
				{
					num10 = num4;
				}
				if (num11 <= num10)
				{
					num10 = num11;
				}
				else
				{
					int num12 = _nodePos[num9];
					while (num10 < num11)
					{
						if (num10 != num3)
						{
							if (_data[pos2 - 1 + num10] == _data[num12 - 1 + num10])
							{
								num10++;
								continue;
							}
							goto IL_020d;
						}
						goto IL_0471;
					}
				}
			}
			else
			{
				num9 = _cur;
				num10 = _nodeDepth[num9];
			}
			byte c;
			int num13;
			int num14;
			while (true)
			{
				if (followLimit < num10)
				{
					if (num10 < _nodeDepth[_nodeToUpdateFollow])
					{
						followLimit = num10;
						_nodeFollow[_nodeToUpdateFollow] = num9;
					}
					else
					{
						followLimit = int.MaxValue;
					}
				}
				if (num10 >= num3)
				{
					break;
				}
				c = _data[pos2 - 1 + num10];
				if (_nodeFollow[num9] == 0)
				{
					num6 = num9;
				}
				else
				{
					num7 = num9;
				}
				num13 = FindChildSlot(num9, c);
				if (num13 < 0)
				{
					goto IL_02cd;
				}
				num14 = _childNode[num13];
				if (num14 >= 0)
				{
					num10++;
					int num15 = _nodeDepth[num14];
					if (num10 < num4)
					{
						num10 = num4;
					}
					if (num10 < num15)
					{
						int num16 = _nodePos[num14];
						while (num10 < num15)
						{
							if (num10 == num3)
							{
								goto IL_0374;
							}
							if (_data[pos2 - 1 + num10] == _data[num16 - 1 + num10])
							{
								num10++;
								continue;
							}
							goto IL_03a5;
						}
					}
					else
					{
						num10 = num15;
					}
					num9 = num14;
					continue;
				}
				goto IL_0314;
				IL_0374:
				num9 = num14;
				break;
			}
			goto IL_0471;
			IL_0421:
			int num18;
			int num17 = MakeNode(pos2, num10, num5, num9, num18, ref followLimit);
			goto IL_04b3;
			IL_0437:
			int otherPos = _nodePos[num9];
			_nodeParent[num9] = _nextNode;
			num17 = MakeNode(pos2, num10, num5, num9, otherPos, ref followLimit);
			goto IL_04b3;
			IL_020d:
			_hash[num8] = _nextNode;
			goto IL_0437;
			IL_02cd:
			AddChild(num9, c, -pos2);
			_nodeToUpdateFollow = ((num6 > 0) ? num6 : num7);
			num17 = _nodePos[num9];
			num5 = num9;
			goto IL_04b3;
			IL_03a5:
			_childNode[num13] = _nextNode;
			num5 = num9;
			num9 = num14;
			goto IL_0437;
			IL_04b3:
			_cur = ((num7 != 0) ? _nodeFollow[num7] : 0);
			_lastMl = num10;
			int num19 = (pos2 - pos) * 8;
			matches[num19] = num10;
			matches[num19 + 1] = pos2 - num17;
			int num20 = 1;
			int num21 = 0;
			for (int num22 = num5; num22 != 0; num22 = _nodeParent[num22])
			{
				if (num20 < 4)
				{
					int num23 = pos2 - _nodePos[num22];
					if (num23 < matches[num19 + (num20 - 1) * 2 + 1])
					{
						int num24 = _nodeDepth[num22];
						if (num24 < 3)
						{
							break;
						}
						matches[num19 + num20 * 2] = num24;
						matches[num19 + num20 * 2 + 1] = num23;
						num20++;
					}
				}
				if (++num21 > 16)
				{
					break;
				}
				_nodePos[num22] = pos2;
			}
			if (num20 < 4)
			{
				matches[num19 + num20 * 2] = 0;
			}
			_pos = pos2 + 1;
			continue;
			IL_0314:
			_childNode[num13] = _nextNode;
			num5 = num9;
			num10++;
			num9 = num14;
			goto IL_03d9;
			IL_03d9:
			num18 = -num9;
			if (num10 < num4)
			{
				num10 = num4;
			}
			while (num10 != num3)
			{
				if (_data[pos2 - 1 + num10] == _data[num18 - 1 + num10])
				{
					num10++;
					continue;
				}
				goto IL_0421;
			}
			goto IL_0471;
			IL_0471:
			int num25 = ((num9 < 0) ? (-num9) : _nodePos[num9]);
			_maxmlOffs = pos2 - num25;
			_lastMl = num3;
			FillTerminated(matches, pos, num);
			_pos = num;
			break;
		}
		for (int i = _pos; i < num2; i++)
		{
			matches[(i - pos) * 8] = 0;
		}
		_pos = num2;
	}

	private void FillTerminated(int[] matches, int startPos, int processEnd)
	{
		for (int i = _pos; i < processEnd; i++)
		{
			int num = (i - startPos) * 8;
			matches[num] = _sizePlus1 - i;
			matches[num + 1] = _maxmlOffs;
			matches[num + 2] = 0;
		}
		_pos = processEnd;
	}

	private int MakeNode(int pos, int curml, int parent, int cur, int otherPos, ref int followLimit)
	{
		int num = _nextNode++;
		_nodeDepth[num] = curml;
		_nodeFollow[num] = 0;
		_nodePos[num] = pos;
		_nodeParent[num] = parent;
		_childStart[num] = 0;
		_childCount[num] = 0;
		_childCapacity[num] = 0;
		AddChild(num, _data[pos - 1 + curml], -pos);
		AddChild(num, _data[otherPos - 1 + curml], cur);
		if (followLimit < curml)
		{
			if (curml < _nodeDepth[_nodeToUpdateFollow])
			{
				followLimit = curml;
				_nodeFollow[_nodeToUpdateFollow] = num;
			}
			else
			{
				followLimit = int.MaxValue;
			}
		}
		_nodeToUpdateFollow = num;
		return otherPos;
	}

	private int FindChildSlot(int node, byte c)
	{
		int num = _childStart[node];
		int num2 = _childCount[node];
		for (int i = 0; i < num2; i++)
		{
			if (_childChar[num + i] == c)
			{
				return num + i;
			}
		}
		return -1;
	}

	private void AddChild(int node, byte c, int value)
	{
		int num = _childCount[node];
		int num2 = _childCapacity[node];
		if (num == num2)
		{
			int num3 = ((num2 == 0) ? 2 : (num2 * 2));
			EnsureSlots(_childUsed + num3);
			int childUsed = _childUsed;
			_childUsed += num3;
			if (num > 0)
			{
				Array.Copy(_childChar, _childStart[node], _childChar, childUsed, num);
				Array.Copy(_childNode, _childStart[node], _childNode, childUsed, num);
			}
			_childStart[node] = childUsed;
			_childCapacity[node] = num3;
		}
		int num4 = _childStart[node] + num;
		_childChar[num4] = c;
		_childNode[num4] = value;
		_childCount[node] = num + 1;
	}

	private void EnsureSlots(int needed)
	{
		if (needed > _childChar.Length)
		{
			int num;
			for (num = _childChar.Length; num < needed; num = checked(num * 2))
			{
			}
			byte[] array = ArrayPool<byte>.Shared.Rent(num);
			int[] array2;
			try
			{
				array2 = ArrayPool<int>.Shared.Rent(num);
			}
			catch
			{
				ArrayPool<byte>.Shared.Return(array);
				throw;
			}
			_childChar.AsSpan(0, _childUsed).CopyTo(array);
			_childNode.AsSpan(0, _childUsed).CopyTo(array2);
			ArrayPool<byte>.Shared.Return(_childChar);
			ArrayPool<int>.Shared.Return(_childNode);
			_childChar = array;
			_childNode = array2;
		}
	}
}
