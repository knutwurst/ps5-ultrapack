// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using System.Linq;

namespace LibUltraPkg.PlayGo;

public static class ProsperoPlayGoLanguages
{
	public sealed record Language(int Id, string Code, string EnglishName, string RussianName)
	{
		public ulong Mask => (ulong)(1L << 63 - Id);
	}

	public const ulong All = ulong.MaxValue;

	public const ulong KnownMask = 18446744065119617024uL;

	public static IReadOnlyList<Language> Supported { get; } = Array.AsReadOnly(new Language[31]
	{
		new Language(0, "ja-JP", "Japanese", "Японский"),
		new Language(1, "en-US", "English (United States)", "Английский (США)"),
		new Language(2, "fr-FR", "French (France)", "Французский (Франция)"),
		new Language(3, "es-ES", "Spanish (Spain)", "Испанский (Испания)"),
		new Language(4, "de-DE", "German", "Немецкий"),
		new Language(5, "it-IT", "Italian", "Итальянский"),
		new Language(6, "nl-NL", "Dutch", "Нидерландский"),
		new Language(7, "pt-PT", "Portuguese (Portugal)", "Португальский (Португалия)"),
		new Language(8, "ru-RU", "Russian", "Русский"),
		new Language(9, "ko-KR", "Korean", "Корейский"),
		new Language(10, "zh-Hant", "Chinese (Traditional)", "Китайский (традиционный)"),
		new Language(11, "zh-Hans", "Chinese (Simplified)", "Китайский (упрощённый)"),
		new Language(12, "fi-FI", "Finnish", "Финский"),
		new Language(13, "sv-SE", "Swedish", "Шведский"),
		new Language(14, "da-DK", "Danish", "Датский"),
		new Language(15, "no-NO", "Norwegian", "Норвежский"),
		new Language(16, "pl-PL", "Polish", "Польский"),
		new Language(17, "pt-BR", "Portuguese (Brazil)", "Португальский (Бразилия)"),
		new Language(18, "en-GB", "English (United Kingdom)", "Английский (Великобритания)"),
		new Language(19, "tr-TR", "Turkish", "Турецкий"),
		new Language(20, "es-419", "Spanish (Latin America)", "Испанский (Латинская Америка)"),
		new Language(21, "ar-AE", "Arabic", "Арабский"),
		new Language(22, "fr-CA", "French (Canada)", "Французский (Канада)"),
		new Language(23, "cs-CZ", "Czech", "Чешский"),
		new Language(24, "hu-HU", "Hungarian", "Венгерский"),
		new Language(25, "el-GR", "Greek", "Греческий"),
		new Language(26, "ro-RO", "Romanian", "Румынский"),
		new Language(27, "th-TH", "Thai", "Тайский"),
		new Language(28, "vi-VN", "Vietnamese", "Вьетнамский"),
		new Language(29, "id-ID", "Indonesian", "Индонезийский"),
		new Language(30, "uk-UA", "Ukrainian", "Украинский")
	});

	public static void Validate(ulong mask)
	{
		switch (mask)
		{
		default:
			if ((mask & 0x1FFFFFFFFL) == 0L)
			{
				break;
			}
			goto case 0uL;
		case 0uL:
			throw new ArgumentOutOfRangeException("mask", "Select at least one supported PlayGo language.");
		case ulong.MaxValue:
			break;
		}
	}

	public static ulong FromCodes(IEnumerable<string> codes)
	{
		ArgumentNullException.ThrowIfNull(codes, "codes");
		ulong num = 0uL;
		foreach (string code in codes)
		{
			num |= (Supported.FirstOrDefault((Language l) => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException("Unsupported PlayGo language: " + code, "codes")).Mask;
		}
		Validate(num);
		if (num != 18446744065119617024uL)
		{
			return num;
		}
		return ulong.MaxValue;
	}

	public static Language DefaultLanguage(ulong mask)
	{
		Validate(mask);
		if ((mask & Supported[1].Mask) == 0L)
		{
			return Supported.First((Language l) => (l.Mask & mask) != 0);
		}
		return Supported[1];
	}
}
