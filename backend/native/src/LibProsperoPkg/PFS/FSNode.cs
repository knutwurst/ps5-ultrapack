#nullable disable
namespace LibProsperoPkg.PFS;

public abstract class FSNode
{
	public FSDir Parent;

	public string name;

	public Inode ino;

	public virtual long Size { get; protected set; }

	public virtual long CompressedSize => Size;

	public string FullPath(string suffix = "")
	{
		if (Parent == null)
		{
			return suffix;
		}
		return Parent.FullPath("/" + name + suffix);
	}
}
