using System.Reflection.PortableExecutable;
using System.Text;

namespace Forge.Core;

public enum PrerequisiteKind { DotNet, VisualCpp, Executable }

internal sealed record BundleStep(string Name, string Arguments, PrerequisiteKind Kind, string Architecture,
    string MinimumVersion, string RuntimeFamily, string DetectionFile, bool Elevate, long Offset = 0, long Length = 0);

internal sealed record BundleUi(string Title, string Installing, string PrerequisiteFailed, string InstallerFailed);

internal sealed record BundleIndex(string Product, BundleUi Ui, long MsiOffset, long MsiLength, List<BundleStep> Steps);

internal static class BundleArchive
{
    private const long Signature = 0x32454C444E424653;
    private const int FooterSize = sizeof(long) * 2 + sizeof(int);
    private const int MaxIndexLength = 4 * 1024 * 1024;

    internal static void Write(Stream destination, string product, BundleUi ui, string msi, IEnumerable<(BundleStep Step, string Path)> prerequisites,
        CancellationToken token)
    {
        long msiOffset = destination.Position;
        long msiLength = Add(msi);
        List<BundleStep> steps = [];
        foreach (var (step, path) in prerequisites)
        {
            long offset = destination.Position;
            steps.Add(step with { Offset = offset, Length = Add(path) });
        }

        long indexOffset = destination.Position;
        using var writer = new BinaryWriter(destination, Encoding.UTF8, leaveOpen: true);
        writer.Write(product);
        writer.Write(ui.Title);
        writer.Write(ui.Installing);
        writer.Write(ui.PrerequisiteFailed);
        writer.Write(ui.InstallerFailed);
        writer.Write(msiOffset);
        writer.Write(msiLength);
        writer.Write(steps.Count);
        foreach (var entry in steps)
        {
            writer.Write(entry.Name);
            writer.Write(entry.Arguments);
            writer.Write((int)entry.Kind);
            writer.Write(entry.Architecture);
            writer.Write(entry.MinimumVersion);
            writer.Write(entry.RuntimeFamily);
            writer.Write(entry.DetectionFile);
            writer.Write(entry.Elevate);
            writer.Write(entry.Offset);
            writer.Write(entry.Length);
        }
        int indexLength = checked((int)(destination.Position - indexOffset));
        writer.Write(indexOffset);
        writer.Write(indexLength);
        writer.Write(Signature);

        long Add(string path)
        {
            using var source = File.OpenRead(path);
            Copy(source, destination, source.Length, token.ThrowIfCancellationRequested);
            return source.Length;
        }
    }

    internal static BundleIndex Read(Stream source)
    {
        using var pe = new PEReader(source, PEStreamOptions.LeaveOpen);
        int certificateStart = pe.PEHeaders.PEHeader?.CertificateTableDirectory.RelativeVirtualAddress ?? 0;
        long end = certificateStart > 0 ? certificateStart : source.Length;
        using var reader = new BinaryReader(source, Encoding.UTF8, leaveOpen: true);
        for (int padding = 0; padding <= 7 && end - padding >= FooterSize; padding++)
        {
            long footer = end - padding - FooterSize;
            source.Position = footer;
            long offset = reader.ReadInt64();
            int size = reader.ReadInt32();
            if (reader.ReadInt64() != Signature || size is <= 0 or > MaxIndexLength || offset < 0 || offset != footer - size)
                continue;

            source.Position = offset;
            byte[] data = new byte[size];
            source.ReadExactly(data);
            using var indexStream = new MemoryStream(data, writable: false);
            using var index = new BinaryReader(indexStream, Encoding.UTF8);
            string product = index.ReadString();
            var ui = new BundleUi(index.ReadString(), index.ReadString(), index.ReadString(), index.ReadString());
            long msiOffset = index.ReadInt64();
            long msiLength = index.ReadInt64();
            int count = index.ReadInt32();
            if (count is < 0 or > 100 || !Contains(msiOffset, msiLength, offset))
                throw new InvalidDataException("This setup package has an invalid payload index.");
            long nextOffset = msiOffset + msiLength;
            List<BundleStep> steps = [];
            for (int i = 0; i < count; i++)
            {
                var step = new BundleStep(index.ReadString(), index.ReadString(), (PrerequisiteKind)index.ReadInt32(), index.ReadString(),
                    index.ReadString(), index.ReadString(), index.ReadString(), index.ReadBoolean(), index.ReadInt64(), index.ReadInt64());
                if (step.Offset != nextOffset || !Contains(step.Offset, step.Length, offset) || !Enum.IsDefined(step.Kind))
                    throw new InvalidDataException("This setup package has an invalid prerequisite index.");
                nextOffset += step.Length;
                steps.Add(step);
            }
            if (nextOffset != offset || indexStream.Position != indexStream.Length)
                throw new InvalidDataException("This setup package has an incomplete payload index.");

            return new BundleIndex(product, ui, msiOffset, msiLength, steps);
        }
        throw new InvalidDataException("The setup package has no embedded installer.");
    }

    internal static void Extract(Stream source, string destination, long offset, long length, Action? progress = null)
    {
        source.Position = offset;
        using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Copy(source, file, length, progress);
    }

    private static bool Contains(long offset, long length, long limit) => offset > 0 && length > 0 && offset <= limit && length <= limit - offset;

    private static void Copy(Stream source, Stream destination, long remaining, Action? progress)
    {
        byte[] buffer = new byte[128 * 1024];
        while (remaining > 0)
        {
            int read = source.Read(buffer.AsSpan(0, (int)Math.Min(buffer.Length, remaining)));
            if (read == 0)
                throw new EndOfStreamException("An installer payload ended early.");
            destination.Write(buffer.AsSpan(0, read));
            progress?.Invoke();
            remaining -= read;
        }
    }
}
