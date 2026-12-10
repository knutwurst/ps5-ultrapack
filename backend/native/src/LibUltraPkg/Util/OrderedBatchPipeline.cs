// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace LibUltraPkg.Util;

internal static class OrderedBatchPipeline
{
	internal static void Run<T>(IReadOnlyList<T> buffers, Func<T, bool> read, Action<T> process, Action<T> write, CancellationToken cancellationToken = default(CancellationToken))
	{
		if (buffers.Count == 0)
		{
			throw new ArgumentException("At least one buffer is required.", "buffers");
		}
		CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		ExceptionDispatchInfo failure;
		try
		{
			BlockingCollection<T> free = new BlockingCollection<T>(buffers.Count);
			try
			{
				BlockingCollection<T> pending = new BlockingCollection<T>(1);
				try
				{
					BlockingCollection<T> ready = new BlockingCollection<T>(1);
					try
					{
						foreach (T buffer in buffers)
						{
							free.Add(buffer);
						}
						failure = null;
						Task task = null;
						Task task2 = null;
						try
						{
							task = Task.Factory.StartNew(() =>
							{
								try
								{
									while (true)
									{
										T val = free.Take(stop.Token);
										if (!read(val))
										{
											break;
										}
										pending.Add(val, stop.Token);
									}
								}
								catch (OperationCanceledException) when (stop.IsCancellationRequested)
								{
								}
								catch (Exception error2)
								{
									Fail(error2);
								}
								finally
								{
									pending.CompleteAdding();
								}
							}, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
							task2 = Task.Factory.StartNew(() =>
							{
								try
								{
									foreach (T item in pending.GetConsumingEnumerable(stop.Token))
									{
										process(item);
										ready.Add(item, stop.Token);
									}
								}
								catch (OperationCanceledException) when (stop.IsCancellationRequested)
								{
								}
								catch (Exception error2)
								{
									Fail(error2);
								}
								finally
								{
									ready.CompleteAdding();
								}
							}, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
							foreach (T item2 in ready.GetConsumingEnumerable(stop.Token))
							{
								write(item2);
								free.Add(item2, stop.Token);
							}
						}
						catch (OperationCanceledException) when (stop.IsCancellationRequested)
						{
						}
						catch (Exception error)
						{
							Fail(error);
						}
						finally
						{
							stop.Cancel();
							task?.GetAwaiter().GetResult();
							task2?.GetAwaiter().GetResult();
						}
						failure?.Throw();
						cancellationToken.ThrowIfCancellationRequested();
					}
					finally
					{
						if (ready != null)
						{
							((IDisposable)ready).Dispose();
						}
					}
				}
				finally
				{
					if (pending != null)
					{
						((IDisposable)pending).Dispose();
					}
				}
			}
			finally
			{
				if (free != null)
				{
					((IDisposable)free).Dispose();
				}
			}
		}
		finally
		{
			if (stop != null)
			{
				((IDisposable)stop).Dispose();
			}
		}
		void Fail(Exception source)
		{
			Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(source), null);
			stop.Cancel();
		}
	}
}
