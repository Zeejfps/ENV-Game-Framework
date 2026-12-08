namespace ZGF.Audio.Sample;

/// <summary>What reading a sound file found.</summary>
internal abstract record FileRead
{
    public sealed record Read(byte[] Bytes) : FileRead;

    public sealed record TooLarge : FileRead;

    public sealed record Unreadable(string Why) : FileRead;

    /// <summary>The file's bytes, refused past <paramref name="limit"/> before any are read: its length taken once and
    /// checked, so a file that grows meanwhile is read only as far as it was, and one that shrinks fails the read.</summary>
    public static FileRead Bounded(string path, long limit)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var length = file.Length;
            if (length > limit || length > Array.MaxLength)
            {
                return new TooLarge();
            }

            var bytes = new byte[length];
            file.ReadExactly(bytes);
            return new Read(bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Unreadable(e.Message);
        }
    }
}
