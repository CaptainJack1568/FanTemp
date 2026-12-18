// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.Unicode;

namespace FanTemp.FanControl;

public static class FanBackup
{
    private const string Product = "FanTemp";
    private const int Version = 1;
    private const int MaxBytes = 4 * 1024 * 1024;
    private sealed record Document(string Product, int FormatVersion, FanSettings Settings);

    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        MaxDepth = 16,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { ConfigureFields } }
    };

    private static void ConfigureFields(JsonTypeInfo type)
    {
        // Omitted curve values must not silently turn into a default 50% curve.
        if (type.Kind != JsonTypeInfoKind.Object || type.Type == typeof(Document)) return;
        foreach (var property in type.Properties)
        {
            if (type.Type == typeof(FanSettings) && property.Name == nameof(FanSettings.Enabled))
                property.ShouldSerialize = static (_, _) => false;
            else
                property.IsRequired = true;
        }
    }

    public static FanSettings Read(string path)
    {
        using var file = File.OpenRead(BackupPath(path));
        long length = file.Length;
        if (length is <= 0 or > MaxBytes) throw new InvalidDataException("Invalid .tfc file size.");
        var bytes = new byte[(int)length];
        file.ReadExactly(bytes);
        ReadOnlySpan<byte> json = bytes;
        if (json.StartsWith(Encoding.UTF8.Preamble)) json = json[Encoding.UTF8.Preamble.Length..];

        var data = JsonSerializer.Deserialize<Document>(json, Format);
        // Accept pre-rename v1 backups as disabled drafts. New files only use FanTemp.
        if (data is not { Product: Product or "TempFanControl", FormatVersion: Version })
            throw new InvalidDataException("Unsupported FanTemp backup.");
        Validate(data.Settings);
        // Never grant hardware access from a file, even if somebody inserted Enabled.
        data.Settings.Enabled = false;
        return data.Settings;
    }

    public static void Write(string path, FanSettings settings)
    {
        string target = BackupPath(path);
        Validate(settings);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(Product, Version, settings), Format);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Backup exceeds 4 MiB.");

        // Commit only a fully flushed file. An interrupted write must leave an
        // existing backup intact and must never touch a pre-existing temp file.
        string temp = Path.Combine(Path.GetDirectoryName(target)!, Path.GetRandomFileName());
        bool ownsTemp = false;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemp = true;
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, target, overwrite: true);
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp) File.Delete(temp);
        }
    }

    private static string BackupPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(fullPath), ".tfc", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(fullPath).Contains(':'))
            throw new InvalidDataException("Expected a .tfc file.");
        return fullPath;
    }

    private static void Validate(FanSettings settings)
    {
        if (!settings.IsValid() || settings.SensorNames.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value is null))
            throw new InvalidDataException("Invalid fan profile data.");
    }
}
