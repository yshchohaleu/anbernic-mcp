namespace AnbernicMcp;

public sealed record Settings(Uri Url, string BackupDir, bool UseUsb)
{
    public static Settings FromEnvironment(Func<string, string?> read)
    {
        var address = read("ANBERNIC_URL") is { Length: > 0 } given ? given.Trim() : "http://muos.local";
        if (!address.Contains("://", StringComparison.Ordinal)) address = "http://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            throw new AnbernicException(ErrorKind.Invalid,
                $"ANBERNIC_URL '{address}' is not a web address. Use one like http://192.168.1.5.");

        var backups = read("ANBERNIC_BACKUP_DIR") is { Length: > 0 } folder
            ? folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AnbernicBackups");

        var useUsb = !"off".Equals(read("ANBERNIC_USB"), StringComparison.OrdinalIgnoreCase);

        return new Settings(url, backups, useUsb);
    }
}
