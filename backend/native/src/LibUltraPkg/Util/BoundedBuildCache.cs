// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace LibUltraPkg.Util;

internal sealed class BoundedBuildCache<TKey, TValue> where TKey : notnull
{
	private sealed class Entry(long charge)
	{
		internal long Charge = charge;

		internal readonly TaskCompletionSource Ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		internal LinkedListNode<TKey>? Node;

		internal TValue Value;

		internal ExceptionDispatchInfo? Error;
	}

	internal const int EntryCharge = 512;

	private readonly object gate = new object();

	private readonly long capacity;

	private readonly Dictionary<TKey, Entry> entries = new Dictionary<TKey, Entry>();

	private readonly LinkedList<TKey> completed = new LinkedList<TKey>();

	private long chargedBytes;

	private long hits;

	private long misses;

	private long bypasses;

	private long evictions;

	private long peakBytes;

	internal (long Hits, long Misses, long Bypasses, long Evictions, long ChargedBytes, long PeakBytes) Statistics
	{
		get
		{
			lock (gate)
			{
				return (Hits: hits, Misses: misses, Bypasses: bypasses, Evictions: evictions, ChargedBytes: chargedBytes, PeakBytes: peakBytes);
			}
		}
	}

	internal BoundedBuildCache(long capacity)
	{
		if (capacity < 0)
		{
			throw new ArgumentOutOfRangeException("capacity");
		}
		this.capacity = capacity;
	}

	internal TValue GetOrAdd(TKey key, int maximumPayloadBytes, Func<bool, TValue> factory, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (maximumPayloadBytes < 0)
		{
			throw new ArgumentOutOfRangeException("maximumPayloadBytes");
		}
		long num = (long)maximumPayloadBytes + 512L;
		bool flag = false;
		Entry value;
		lock (gate)
		{
			if (entries.TryGetValue(key, out value))
			{
				hits++;
				if (value.Node != null)
				{
					Touch(value);
					return value.Value;
				}
			}
			else
			{
				misses++;
				if (num <= capacity)
				{
					while (chargedBytes > capacity - num)
					{
						LinkedListNode<TKey> first = completed.First;
						if (first == null)
						{
							break;
						}
						Entry entry = entries[first.Value];
						entries.Remove(first.Value);
						completed.RemoveFirst();
						chargedBytes -= entry.Charge;
						evictions++;
					}
					if (chargedBytes <= capacity - num)
					{
						value = new Entry(num);
						entries.Add(key, value);
						chargedBytes += num;
						peakBytes = Math.Max(peakBytes, chargedBytes);
						flag = true;
					}
				}
				if (value == null)
				{
					bypasses++;
				}
			}
		}
		if (value == null)
		{
			return factory(arg: false);
		}
		if (!flag)
		{
			value.Ready.Task.WaitAsync(cancellationToken).GetAwaiter().GetResult();
			lock (gate)
			{
				value.Error?.Throw();
				return value.Value;
			}
		}
		try
		{
			TValue val = factory(arg: true);
			lock (gate)
			{
				value.Value = val;
				value.Node = completed.AddLast(key);
				value.Ready.SetResult();
			}
			return val;
		}
		catch (Exception source)
		{
			lock (gate)
			{
				entries.Remove(key);
				chargedBytes -= value.Charge;
				value.Error = ExceptionDispatchInfo.Capture(source);
				value.Ready.TrySetResult();
			}
			throw;
		}
	}

	internal void Compact(TKey key, TValue value)
	{
		lock (gate)
		{
			if (entries.TryGetValue(key, out Entry value2) && value2.Node != null)
			{
				value2.Value = value;
				chargedBytes -= value2.Charge - 512;
				value2.Charge = 512L;
				Touch(value2);
			}
		}
	}

	internal void Clear()
	{
		lock (gate)
		{
			entries.Clear();
			entries.TrimExcess();
			completed.Clear();
			chargedBytes = 0L;
		}
	}

	private void Touch(Entry entry)
	{
		LinkedListNode<TKey> node = entry.Node;
		if (node != null)
		{
			completed.Remove(node);
			completed.AddLast(node);
		}
	}
}
