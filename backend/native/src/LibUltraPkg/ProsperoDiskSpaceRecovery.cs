// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.IO;
using System.Threading;

namespace LibUltraPkg;

public static class ProsperoDiskSpaceRecovery
{
	internal sealed class Session(Func<ProsperoDiskFullInfo, bool> retry, CancellationToken token)
	{
		private readonly object gate = new object();

		private long generation;

		private bool canceled;

		internal long Generation => Interlocked.Read(in generation);

		internal void Recover(string path, IOException error, long observedGeneration)
		{
			lock (gate)
			{
				token.ThrowIfCancellationRequested();
				if (canceled)
				{
					throw new OperationCanceledException("Build canceled while waiting for disk space.", token);
				}
				if (observedGeneration == generation)
				{
					if (!retry(new ProsperoDiskFullInfo(path, error)))
					{
						canceled = true;
						throw new OperationCanceledException("Build canceled while waiting for disk space.", token);
					}
					token.ThrowIfCancellationRequested();
					Interlocked.Increment(ref generation);
				}
			}
		}

		internal void Close()
		{
			lock (gate)
			{
				canceled = true;
			}
		}
	}

	private sealed class Scope(Session? previous, Session session) : IDisposable
	{
		private bool disposed;

		public void Dispose()
		{
			if (!disposed)
			{
				disposed = true;
				CurrentSession.Value = previous;
				session.Close();
			}
		}
	}

	private static readonly AsyncLocal<Session?> CurrentSession = new AsyncLocal<Session>();

	internal static Session? Current => CurrentSession.Value;

	public static IDisposable BeginScope(Func<ProsperoDiskFullInfo, bool> retry, CancellationToken cancellationToken = default(CancellationToken))
	{
		ArgumentNullException.ThrowIfNull(retry, "retry");
		Session? value = CurrentSession.Value;
		Session session = new Session(retry, cancellationToken);
		CurrentSession.Value = session;
		return new Scope(value, session);
	}

	internal static bool IsDiskFull(IOException error)
	{
		int hResult = error.HResult;
		if (hResult == -2147024857 || hResult == -2147024784)
		{
			return true;
		}
		return false;
	}
}
