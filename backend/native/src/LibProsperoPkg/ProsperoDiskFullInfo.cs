using System.IO;

namespace LibProsperoPkg;

public sealed record ProsperoDiskFullInfo(string Path, IOException Error);
