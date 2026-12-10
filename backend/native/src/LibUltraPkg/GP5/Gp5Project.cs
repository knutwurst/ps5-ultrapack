// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Serialization;

namespace LibUltraPkg.GP5;

[XmlRoot(ElementName = "psproject")]
public sealed class Gp5Project
{
	private static readonly XmlSerializerNamespaces EmptyNamespaces = new XmlSerializerNamespaces(new XmlQualifiedName[1] { XmlQualifiedName.Empty });

	[XmlAttribute("fmt")]
	public string Format { get; set; } = "gp5";

	[XmlAttribute("version")]
	public int Version { get; set; } = 1000;

	[XmlIgnore]
	public bool VersionSpecified { get; set; }

	[XmlElement(ElementName = "volume", Order = 1)]
	public Gp5Volume Volume { get; set; } = new Gp5Volume();

	[XmlElement(ElementName = "global_exclude", Order = 2)]
	public string GlobalExclude { get; set; } = "";

	[XmlElement(ElementName = "rootdir", Order = 3)]
	public Gp5RootDir RootDir { get; set; } = new Gp5RootDir();

	[XmlArray(ElementName = "files", Order = 4)]
	[XmlArrayItem(ElementName = "file", Type = typeof(Gp5File))]
	public List<Gp5File> Files { get; set; } = new List<Gp5File>();

	[XmlIgnore]
	public bool FilesSpecified { get; set; }

	[XmlArray(ElementName = "folders", Order = 5)]
	[XmlArrayItem(ElementName = "dir", Type = typeof(Gp5Dir))]
	public List<Gp5Dir> Folders { get; set; } = new List<Gp5Dir>();

	[XmlIgnore]
	public bool FoldersSpecified { get; set; }

	[XmlIgnore]
	public Gp5Layout Layout
	{
		get
		{
			if (!FilesSpecified && !FoldersSpecified && Files.Count <= 0 && Folders.Count <= 0)
			{
				return Gp5Layout.Normal;
			}
			return Gp5Layout.Flat;
		}
	}

	public bool ShouldSerializeGlobalExclude()
	{
		return Layout == Gp5Layout.Normal;
	}

	public bool ShouldSerializeRootDir()
	{
		return Layout == Gp5Layout.Normal;
	}

	public bool ShouldSerializeFiles()
	{
		if (!FilesSpecified)
		{
			return Files.Count > 0;
		}
		return true;
	}

	public bool ShouldSerializeFolders()
	{
		if (!FoldersSpecified)
		{
			return Folders.Count > 0;
		}
		return true;
	}

	public static Gp5Project Create(Gp5VolumeType type, string passcode = "00000000000000000000000000000000")
	{
		return new Gp5Project
		{
			FilesSpecified = true,
			Volume = new Gp5Volume
			{
				VolumeTypeName = type.ToString(),
				Package = new Gp5Package
				{
					Passcode = passcode
				}
			}
		};
	}

	public static void WriteTo(Gp5Project project, Stream stream)
	{
		ArgumentNullException.ThrowIfNull(project, "project");
		ArgumentNullException.ThrowIfNull(stream, "stream");
		EnsureDefaultPlayGoScenario(project);
		project.FilesSpecified |= project.Files.Count != 0;
		project.FoldersSpecified |= project.Folders.Count != 0;
		PrepareFiles(project.Files);
		PrepareFiles(project.RootDir.Files);
		foreach (Gp5Dir folder in project.Folders)
		{
			PrepareDirectory(folder);
		}
		foreach (Gp5Dir directory in project.RootDir.Directories)
		{
			PrepareDirectory(directory);
		}
		XmlWriterSettings settings = new XmlWriterSettings
		{
			Indent = true,
			IndentChars = "  ",
			Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
			OmitXmlDeclaration = false
		};
		using (XmlWriter xmlWriter = XmlWriter.Create(stream, settings))
		{
			new XmlSerializer(typeof(Gp5Project)).Serialize(xmlWriter, project, EmptyNamespaces);
		}
		static void PrepareDirectory(Gp5Dir directory)
		{
			directory.ChunkSpecified |= directory.Chunk != 0;
			directory.VirtualSpecified |= directory.Virtual;
			PrepareFiles(directory.Files);
			foreach (Gp5Dir directory2 in directory.Directories)
			{
				PrepareDirectory(directory2);
			}
		}
		static void PrepareFiles(List<Gp5File> files)
		{
			foreach (Gp5File file in files)
			{
				file.ChunkSpecified |= file.Chunk != 0;
			}
		}
	}

	public static void WriteTo(Gp5Project project, string path)
	{
		using FileStream stream = File.Create(path);
		WriteTo(project, stream);
	}

	public static Gp5Project ReadFrom(Stream stream)
	{
		ArgumentNullException.ThrowIfNull(stream, "stream");
		Gp5Project gp5Project = (Gp5Project)new XmlSerializer(typeof(Gp5Project)).Deserialize(stream);
		EnsureDefaultPlayGoScenario(gp5Project);
		return gp5Project;
	}

	public static Gp5Project ReadFrom(string path)
	{
		using FileStream stream = File.OpenRead(path);
		return ReadFrom(stream);
	}

	private static void EnsureDefaultPlayGoScenario(Gp5Project project)
	{
		Gp5ChunkInfo gp5ChunkInfo = project.Volume?.ChunkInfo;
		if (gp5ChunkInfo == null)
		{
			return;
		}
		Gp5ChunkInfo gp5ChunkInfo2 = gp5ChunkInfo;
		if (gp5ChunkInfo2.ChunkSet == null)
		{
			Gp5Chunks gp5Chunks = (gp5ChunkInfo2.ChunkSet = new Gp5Chunks());
		}
		gp5ChunkInfo2 = gp5ChunkInfo;
		Gp5Scenarios gp5Scenarios;
		if (gp5ChunkInfo2.Scenarios == null)
		{
			gp5Scenarios = (gp5ChunkInfo2.Scenarios = new Gp5Scenarios());
		}
		gp5Scenarios = gp5ChunkInfo.Scenarios;
		if (gp5Scenarios.Items == null)
		{
			List<Gp5Scenario> list = (gp5Scenarios.Items = new List<Gp5Scenario>());
		}
		if (gp5ChunkInfo.Scenarios.Items.Count != 0)
		{
			if (gp5ChunkInfo.ScenarioCount < 1)
			{
				gp5ChunkInfo.ScenarioCount = gp5ChunkInfo.Scenarios.Items.Count;
			}
			return;
		}
		int chunkCount = gp5ChunkInfo.ChunkCount;
		int num = ((chunkCount < 1 || chunkCount > 255) ? 1 : gp5ChunkInfo.ChunkCount);
		string chunks = ((num == 1) ? "0" : $"0-{num - 1}");
		gp5ChunkInfo.ScenarioCount = 1;
		gp5ChunkInfo.Scenarios.DefaultId = 0;
		gp5ChunkInfo.Scenarios.Items.Add(new Gp5Scenario
		{
			Id = 0,
			Type = "playmode",
			InitialChunkCount = num,
			Label = "Scenario #0",
			Chunks = chunks
		});
	}
}
