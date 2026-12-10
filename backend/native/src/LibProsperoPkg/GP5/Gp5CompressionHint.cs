using System.Xml.Serialization;

namespace LibProsperoPkg.GP5;

public sealed class Gp5CompressionHint
{
	[XmlAttribute("offset")]
	public string Offset { get; set; } = "0";

	[XmlAttribute("length")]
	public string Length { get; set; } = "0";

	[XmlAttribute("shuffle")]
	public string Shuffle { get; set; } = "SCE_PFS_SHUFFLE_PATTERN_NONE";
}
