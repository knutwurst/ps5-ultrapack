namespace LibProsperoPkg.Content;

internal sealed record SelfRewritePlan(bool RewriteMagic, bool HasVersionTrailer, long PatchOffset, byte[] Patch)
{
	public bool RequiresRewrite
	{
		get
		{
			if (!RewriteMagic)
			{
				return Patch.Length != 0;
			}
			return true;
		}
	}
}
