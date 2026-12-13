using System.Text;
using MintServer.NteProtocol.Wire;

namespace MintServer.NteProtocol.GameSdk;

/// <summary>Current native OnGameDataFirstSync: LZ4 block, trailing LE decoded length, then FlatBuffer.</summary>
public static class MapRecordArchive
{
    public const uint MessageId = 1649;
    public const int MaximumMailAttachmentLength = 8192;

    public static byte[] Build(ulong roleId, IReadOnlyList<string> teleports, IReadOnlyList<string> fog)
        => Build(roleId, teleports, fog, null);

    public static byte[] Build(ulong roleId, IReadOnlyList<string> teleports, IReadOnlyList<string> fog,
        IReadOnlyList<MailRecord>? mail)
    {
        if (roleId == 0) throw new InvalidDataException("Map snapshot requires a role ID.");
        using var archive = new MemoryStream();
        using (var writer = new BinaryWriter(archive, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0); // Native property count.
            writer.Write(mail == null ? 2 : 3); // Native record count.
            WriteRecord(writer, "TeleportRecord", teleports, activated: true);
            WriteRecord(writer, "MiniMapFogRecord", fog, activated: false);
            if (mail != null) WriteMail(writer, mail);
        }
        var flat = FlatTable.Build(roleId, archive.ToArray());
        if (flat.Length > 900_000) throw new InvalidDataException("Map snapshot exceeds the bounded GameSDK frame budget.");
        using var compressed = new MemoryStream();
        using var output = new BinaryWriter(compressed, Encoding.UTF8, leaveOpen: true);
        // One final literal sequence needs no third-party codec and preserves native LZ4 framing.
        output.Write((byte)(Math.Min(flat.Length, 15) << 4));
        if (flat.Length >= 15)
        {
            var remaining = flat.Length - 15;
            while (remaining >= 255) { output.Write((byte)255); remaining -= 255; }
            output.Write((byte)remaining);
        }
        output.Write(flat);
        output.Write(flat.Length);
        return compressed.ToArray();
    }

    private static void WriteRecord(BinaryWriter writer, string name, IReadOnlyList<string> ids, bool activated)
    {
        if (ids.Count > 10000 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count
            || ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 128 || id.Any(char.IsControl)))
            throw new InvalidDataException("Invalid map record IDs.");
        String(writer, name, Encoding.UTF8);
        writer.Write(Math.Max(1000, ids.Count));
        writer.Write(ids.Count);
        writer.Write(activated ? 2 : 1);
        writer.Write(false);
        writer.Write((byte)8); // Native wide string.
        if (activated) writer.Write((byte)2); // Native signed int32 state.
        foreach (var id in ids)
        {
            String(writer, id, Encoding.Unicode);
            if (activated) writer.Write(1);
        }
    }

    private static void String(BinaryWriter writer, string text, Encoding encoding)
    {
        var bytes = encoding.GetBytes(text + '\0');
        writer.Write(bytes.Length); writer.Write(bytes);
    }

    private static void WriteMail(BinaryWriter writer, IReadOnlyList<MailRecord> mail)
    {
        if (mail.Count > 100 || mail.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count() != mail.Count)
            throw new InvalidDataException("Invalid native mailbox size or duplicate IDs.");
        String(writer, "MailRecord", Encoding.UTF8);
        writer.Write(100);
        writer.Write(mail.Count);
        writer.Write(19);
        writer.Write(false);
        writer.Write(new byte[] { 8, 2, 2, 8, 8, 8, 8, 8, 8, 8, 3, 3, 2, 2, 2, 2, 2, 2, 8 });
        foreach (var row in mail)
        {
            if (string.IsNullOrWhiteSpace(row.Id) || row.Id.Length > 128 || row.Title.Length > 256
                || row.Subtitle.Length > 256 || row.Sender.Length > 128 || row.Body.Length > 8192
                || row.Attachments.Length > MaximumMailAttachmentLength || row.SentUtc < 0 || row.ExpiresUtc <= row.SentUtc)
                throw new InvalidDataException("Invalid native mail record.");
            String(writer, row.Id, Encoding.Unicode);
            writer.Write(2); // MT_PLAYER: server-owned per-player mail.
            writer.Write(0); // MT_Sub_Default.
            foreach (var text in new[] { row.Title, row.Subtitle, row.Body, "", row.Sender, row.Attachments, "" })
                String(writer, text, Encoding.Unicode);
            writer.Write(row.SentUtc);
            writer.Write(row.ExpiresUtc);
            writer.Write(32); // Mail reward path used by native single/all-claim handlers.
            writer.Write(row.Starred ? 1 : 0);
            writer.Write(row.Read ? 1 : 0);
            writer.Write(row.Claimed ? 1 : 0);
            writer.Write(2); // MS_Normal.
            writer.Write(0); // Finite lifetime.
            String(writer, "", Encoding.Unicode); // Hyperlinks.
        }
    }
}

public sealed record MailRecord(string Id, string Title, string Subtitle, string Body, string Sender,
    string Attachments, long SentUtc, long ExpiresUtc, bool Starred, bool Read, bool Claimed);
