// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Diagnostics;

namespace LibUltraPkg.Util;

internal sealed class ProsperoProgressReporter
{
	private readonly Action<string>? logger;

	private readonly string operation;

	private readonly long totalUnits;

	private readonly long bytesPerUnit;

	private readonly int percentageStep;

	private int nextPercentage;

	private long nextUnitThreshold;

	private readonly long startedAt = Stopwatch.GetTimestamp();

	private readonly long reportIntervalTicks;

	private long nextTimeReport;

	private long lastReportedUnits;

	public ProsperoProgressReporter(Action<string>? logger, string operation, long totalUnits, long bytesPerUnit = 0L, int percentageStep = 10, int reportIntervalSeconds = 2)
	{
		if (totalUnits < 0)
		{
			throw new ArgumentOutOfRangeException("totalUnits");
		}
		if (bytesPerUnit < 0)
		{
			throw new ArgumentOutOfRangeException("bytesPerUnit");
		}
		if ((percentageStep < 1 || percentageStep > 100) ? true : false)
		{
			throw new ArgumentOutOfRangeException("percentageStep");
		}
		if (reportIntervalSeconds < 1)
		{
			throw new ArgumentOutOfRangeException("reportIntervalSeconds");
		}
		this.logger = logger;
		this.operation = operation;
		this.totalUnits = totalUnits;
		this.bytesPerUnit = bytesPerUnit;
		this.percentageStep = percentageStep;
		reportIntervalTicks = checked(reportIntervalSeconds * Stopwatch.Frequency);
		nextTimeReport = startedAt + reportIntervalTicks;
		nextPercentage = percentageStep;
		nextUnitThreshold = UnitThreshold(nextPercentage);
		if (logger != null && totalUnits > 0)
		{
			logger(operation + ": started (" + ((bytesPerUnit > 0) ? FormatBytes(checked(totalUnits * bytesPerUnit)) : $"{totalUnits:N0} blocks") + " total).");
		}
	}

	public void Report(long completedUnits)
	{
		if (logger == null || totalUnits == 0L)
		{
			return;
		}
		completedUnits = Math.Clamp(completedUnits, 0L, totalUnits);
		long timestamp = Stopwatch.GetTimestamp();
		bool flag = timestamp >= nextTimeReport && completedUnits > lastReportedUnits;
		if (completedUnits < nextUnitThreshold && completedUnits != totalUnits && !flag)
		{
			return;
		}
		int num = ((completedUnits == totalUnits) ? 100 : ((int)((decimal)completedUnits * 100m / (decimal)totalUnits)));
		if (num >= nextPercentage || completedUnits == totalUnits || flag)
		{
			int num2;
			if (completedUnits == totalUnits)
			{
				num2 = 100;
			}
			else
			{
				num2 = (flag ? num : Math.Min(100, num / percentageStep * percentageStep));
			}
			if (num2 >= nextPercentage || flag)
			{
				string value = ((bytesPerUnit > 0) ? checked(FormatBytes(completedUnits * bytesPerUnit) + " / " + FormatBytes(totalUnits * bytesPerUnit)) : $"{completedUnits:N0} / {totalUnits:N0} blocks");
				string value2 = ((bytesPerUnit > 0) ? $"; {(double)completedUnits * (double)bytesPerUnit / Math.Max(Stopwatch.GetElapsedTime(startedAt, timestamp).TotalSeconds, 0.001) / 1048576.0:F1} MiB/s" : "");
				logger($"{operation}: {num2}% ({value}{value2}).");
				lastReportedUnits = completedUnits;
				nextTimeReport = timestamp + reportIntervalTicks;
				nextPercentage = ((num2 >= 100) ? 101 : Math.Min(100, (num2 / percentageStep + 1) * percentageStep));
				nextUnitThreshold = ((nextPercentage > 100) ? long.MaxValue : UnitThreshold(nextPercentage));
			}
		}
	}

	private long UnitThreshold(int percentage)
	{
		return (long)Math.Ceiling((decimal)totalUnits * (decimal)percentage / 100m);
	}

	public static string FormatBytes(long bytes)
	{
		if (!((double)bytes >= 1073741824.0))
		{
			if (!((double)bytes >= 1048576.0))
			{
				if (!((double)bytes >= 1024.0))
				{
					return $"{bytes:N0} B";
				}
				return $"{(double)bytes / 1024.0:N1} KiB";
			}
			return $"{(double)bytes / 1048576.0:N1} MiB";
		}
		return $"{(double)bytes / 1073741824.0:N2} GiB";
	}
}
