using System.Buffers.Binary;
using System.Windows;
using System.Windows.Media;

namespace VideoTrayApp;

internal static class Fixture
{
    internal static void Assert(bool pass, string description)
    {
        if (!pass) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }

    internal static async Task Wait(Func<bool> predicate, string message = "Expected UI state did not appear.")
    {
        long until = Environment.TickCount64 + 12000;
        while (!predicate())
        {
            if (Environment.TickCount64 > until) throw new TimeoutException(message);
            await Task.Delay(40);
        }
    }

    internal static IEnumerable<T> Visuals<T>(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Visuals<T>(child)) yield return nested;
        }
    }

    // Minimal ISO BMFF movie metadata for TagLib and the embedded date reader.
    // A zero creation field represents an undated MP4.
    internal static void WriteMp4(string path, DateTime createdUtc, int seconds, byte id)
    {
        var epoch = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var created = createdUtc.Kind == DateTimeKind.Local ? createdUtc.ToUniversalTime() : createdUtc;
        uint stamp = created == default ? 0 : checked((uint)(created - epoch).TotalSeconds);
        using var writer = new BinaryWriter(File.Create(path));
        void UInt32(uint value) => writer.Write(BinaryPrimitives.ReverseEndianness(value));
        UInt32(24); writer.Write("ftypisom"u8); UInt32(0); writer.Write("isommp42"u8);
        UInt32(116); writer.Write("moov"u8);
        UInt32(108); writer.Write("mvhd"u8);
        UInt32(0); UInt32(stamp); UInt32(stamp);
        UInt32(1000); UInt32(checked((uint)seconds * 1000));
        UInt32(0x00010000); writer.Write(new byte[] { 1, 0 }); writer.Write(new byte[10]);
        UInt32(0x00010000); UInt32(0); UInt32(0);
        UInt32(0); UInt32(0x00010000); UInt32(0);
        UInt32(0); UInt32(0); UInt32(0x40000000);
        writer.Write(new byte[24]); UInt32(1);
        // Vary identity without changing the file size, duration or recorded date.
        UInt32(10); writer.Write("free"u8); writer.Write(id); writer.Write((byte)0);
    }
}
