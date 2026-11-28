using System.Security.Cryptography;
using System.Text;

namespace AppBureau.Games;

/// <summary>Une partie lue dans un replay local de Fortnite (Saved\Demos).</summary>
public sealed record FortniteMatch(
    string File,
    DateTimeOffset Date,
    TimeSpan Duration,
    int Placement,
    int TotalPlayers,
    int Kills,
    int Assists,
    int Revives,
    int DamageDealt,
    int DamageTaken,
    int DamageToStructures,
    double Accuracy,
    int MaterialsGathered,
    int MaterialsUsed,
    double DistanceKm)
{
    public bool Won => Placement == 1;
}

/// <summary>
/// Lit les replays que Fortnite enregistre tout seul sur ce PC (%LOCALAPPDATA%\FortniteGame\Saved\Demos).
/// On ne décode que les « événements » du replay (stats de fin de partie, classement de l'équipe, éliminations),
/// pas le flux réseau : c'est rapide et ça donne kills, top, dégâts… de chaque partie, sans compte ni clé.
/// Fortnite garde un nombre limité de replays : l'app garde le résumé de chaque partie lue (cache).
/// </summary>
public static class FortniteReplays
{
    private const uint Magic = 0x1CA2E27F;

    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortniteGame", "Saved", "Demos");

    public static IEnumerable<FileInfo> Files() =>
        Directory.Exists(Folder)
            ? new DirectoryInfo(Folder).EnumerateFiles("*.replay")
            : [];

    /// <summary>Lit un replay ; null s'il est illisible, encore en cours d'écriture, ou sans stats de fin de partie.</summary>
    public static FortniteMatch? Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new BinaryReader(stream);
            return Parse(r, Path.GetFileName(path));
        }
        catch (Exception e) when (e is IOException or EndOfStreamException or InvalidDataException or CryptographicException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static FortniteMatch? Parse(BinaryReader r, string file)
    {
        if (r.ReadUInt32() != Magic)
            return null;
        var fileVersion = r.ReadUInt32();
        if (fileVersion >= 7)
        {
            // Versions personnalisées : (GUID + int32) × n.
            var count = r.ReadInt32();
            if (count is < 0 or > 64)
                return null;
            r.BaseStream.Position += count * 20L;
        }
        var lengthMs = r.ReadUInt32();
        r.ReadUInt32(); // networkVersion
        r.ReadUInt32(); // changelist
        ReadFString(r); // friendlyName
        var isLive = r.ReadUInt32() != 0;
        long ticks = fileVersion >= 3 ? r.ReadInt64() : 0;
        if (fileVersion >= 2)
            r.ReadUInt32(); // isCompressed
        byte[] key = [];
        var encrypted = false;
        if (fileVersion >= 6)
        {
            encrypted = r.ReadUInt32() != 0;
            var keyLength = r.ReadInt32();
            if (keyLength is < 0 or > 64)
                return null;
            key = r.ReadBytes(keyLength);
        }
        if (isLive || (encrypted && key.Length != 32))
            return null;

        using var aes = Aes.Create();
        if (encrypted)
            aes.Key = key;

        byte[]? matchStats = null, teamStats = null;
        var stream = r.BaseStream;
        while (stream.Position + 8 <= stream.Length)
        {
            var type = r.ReadUInt32();
            var size = r.ReadInt32();
            if (size < 0 || stream.Position + size > stream.Length)
                break;
            var end = stream.Position + size;
            if (type == 3 && fileVersion >= 4)
            {
                ReadFString(r); // id
                var group = ReadFString(r);
                var metadata = ReadFString(r);
                r.ReadUInt32();
                r.ReadUInt32();
                var length = r.ReadInt32();
                if (length >= 0 && stream.Position + length <= end)
                {
                    var kind = group == "AthenaReplayBrowserEvents" ? metadata : group;
                    if (kind is "AthenaMatchStats" or "AthenaMatchTeamStats")
                    {
                        var data = r.ReadBytes(length);
                        if (encrypted)
                            data = aes.DecryptEcb(data, PaddingMode.None);
                        if (kind == "AthenaMatchStats")
                            matchStats = data;
                        else
                            teamStats = data;
                    }
                }
            }
            stream.Position = end;
        }

        if (matchStats is not { Length: >= 48 })
            return null;

        var m = new BinaryReader(new MemoryStream(matchStats));
        m.ReadUInt32();
        var accuracy = m.ReadSingle();
        var assists = m.ReadUInt32();
        var kills = m.ReadUInt32();
        var weaponDamage = m.ReadUInt32();
        var otherDamage = m.ReadUInt32();
        var revives = m.ReadUInt32();
        var damageTaken = m.ReadUInt32();
        var structures = m.ReadUInt32();
        var gathered = m.ReadUInt32();
        var used = m.ReadUInt32();
        var traveled = m.ReadUInt32();

        int placement = 0, total = 0;
        if (teamStats is { Length: >= 12 })
        {
            var t = new BinaryReader(new MemoryStream(teamStats));
            t.ReadUInt32();
            placement = (int)t.ReadUInt32();
            total = (int)t.ReadUInt32();
        }

        // DateTime UE = ticks de 100 ns depuis l'an 1, comme .NET ; heure locale (celle du nom du fichier).
        var date = ticks > 0 && ticks < DateTime.MaxValue.Ticks
            ? new DateTimeOffset(new DateTime(ticks, DateTimeKind.Local))
            : DateTimeOffset.MinValue;

        return new FortniteMatch(file, date, TimeSpan.FromMilliseconds(lengthMs), placement, total,
            (int)kills, (int)assists, (int)revives, (int)weaponDamage + (int)otherDamage, (int)damageTaken, (int)structures,
            Math.Clamp(accuracy, 0, 1), (int)gathered, (int)used, traveled / 100_000.0);
    }

    private static string ReadFString(BinaryReader r)
    {
        var length = r.ReadInt32();
        if (length == 0)
            return "";
        if (length < 0)
        {
            if (length < -4096)
                throw new InvalidDataException();
            var bytes = r.ReadBytes(-length * 2);
            return Encoding.Unicode.GetString(bytes).TrimEnd('\0');
        }
        if (length > 4096)
            throw new InvalidDataException();
        return Encoding.ASCII.GetString(r.ReadBytes(length)).TrimEnd('\0');
    }
}
