using System.Text;
using Tarvis.Protocol;

namespace Tarvis.Core;

public interface IProfileVault
{
    ProfileStore Load();
    void Save(ProfileStore value);
}

public static class LocalDocuments
{
    public static async Task<string> ReadAsync(string path, CancellationToken token = default)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16384, useAsync: true);
        if (input.Length > TransferDocuments.MaxDocumentChars) throw new InvalidDataException();
        return await TransferDocuments.ReadAsync(input, token);
    }
    public static Task WriteAsync(string path, string content, bool overwrite, CancellationToken token = default) =>
        WriteAtomicallyAsync(path, overwrite, async (output, cancel) =>
        {
            await using var writer = new StreamWriter(output, new UTF8Encoding(false, true), leaveOpen: true);
            await writer.WriteAsync(content.AsMemory(), cancel); await writer.FlushAsync(cancel);
        }, token);

    public static Task WriteBytesAsync(string path, ReadOnlyMemory<byte> content, bool overwrite, CancellationToken token = default) =>
        WriteAtomicallyAsync(path, overwrite, async (output, cancel) => await output.WriteAsync(content, cancel), token);

    private static async Task WriteAtomicallyAsync(string path, bool overwrite, Func<FileStream, CancellationToken, Task> write, CancellationToken token)
    {
        string destination = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16384, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await write(output, token); await output.FlushAsync(token); output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public static async Task<string> ReadTextAsync(TextReader input, int maxChars, bool oneLine, CancellationToken token)
    {
        var value = new StringBuilder(); char[] buffer = new char[oneLine ? 1 : 4096];
        try
        {
            int count;
            while ((count = await input.ReadAsync(buffer.AsMemory(), token)) != 0)
            {
                if (oneLine && buffer[0] == '\n') break;
                if (value.Length + count > maxChars) throw new FormatException();
                value.Append(buffer, 0, count);
            }
            return oneLine ? value.ToString().TrimEnd('\r') : value.ToString();
        }
        finally { Array.Clear(buffer); value.Clear(); }
    }
}
