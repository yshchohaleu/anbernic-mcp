namespace AnbernicMcp.Device;

/// <summary>A location on the handheld: one of the dashboard's storage roots and a '/'-separated path below it.</summary>
public sealed record DevicePath
{
    private static readonly string[] Roots = ["mmc", "sdcard", "usb", "system", "boot"];
    private const string WritableSystem = "share/info/config/";

    private DevicePath(string root, string relative)
    {
        Root = root;
        Relative = relative;
    }

    public string Root { get; }

    public string Relative { get; }

    public static DevicePath Of(string root, string relative = "")
    {
        if (!Roots.Contains(root))
            throw new AnbernicException(ErrorKind.Invalid,
                $"Unknown storage '{root}'. Use one of: {string.Join(", ", Roots)}.");

        if (relative.Length > 0 &&
            (relative.Any(c => c < 0x20 || c == '\\') || relative.Split('/').Any(s => s is "" or "." or "..")))
            throw new AnbernicException(ErrorKind.Invalid,
                $"'{relative}' is not a valid path. Use names separated by '/', with no leading slash and no '..'.");

        return new DevicePath(root, relative);
    }

    public bool IsCard => Root is "mmc" or "sdcard" or "usb";

    public string Name => Relative.Length == 0 ? Root : Relative[(Relative.LastIndexOf('/') + 1)..];

    public DevicePath? Parent => Relative.Length == 0
        ? null
        : new DevicePath(Root, Relative[..Math.Max(Relative.LastIndexOf('/'), 0)]);

    public DevicePath Combine(string child) => Of(Root, Relative.Length == 0 ? child : $"{Relative}/{child}");

    /// <summary>A folder at the top of a card, or directly inside MUOS. These are never removed.</summary>
    public bool IsMainFolder
    {
        get
        {
            var segments = Relative.Split('/');
            return IsCard && Relative.Length > 0 &&
                   (segments.Length == 1 ||
                    (segments.Length == 2 && segments[0].Equals("MUOS", StringComparison.OrdinalIgnoreCase)));
        }
    }

    /// <summary>Throws unless a person may name this path to be removed.</summary>
    public void EnsureRemovable()
    {
        var reason =
            !IsCard ? "only what is on a card is removed" :
            Relative.Length == 0 ? "a whole storage is never removed" :
            Relative.Split('/').Any(s => s.StartsWith('.'))
                ? "names starting with a dot cannot be named; they go with the folder that holds them"
                : null;

        if (reason is not null)
            throw new AnbernicException(ErrorKind.Refused, $"Refusing to remove {this}: {reason}.");
    }

    /// <summary>Throws unless the server is allowed to create or change this path.</summary>
    public void EnsureWritable()
    {
        var reason =
            Relative.Length == 0 ? "a whole storage cannot be written" :
            Root == "boot" ? "the boot partition is never written" :
            Root == "system" && !Relative.StartsWith(WritableSystem, StringComparison.Ordinal)
                ? $"only {WritableSystem} may be written on the system partition" :
            Relative.Split('/').Any(s => s.StartsWith('.')) ? "names starting with a dot cannot be written" :
            null;

        if (reason is not null)
            throw new AnbernicException(ErrorKind.Refused, $"Refusing to write {this}: {reason}.");
    }

    public string ToUrlPath() => Relative.Length == 0
        ? Root
        : $"{Root}/{string.Join('/', Relative.Split('/').Select(Uri.EscapeDataString))}";

    public override string ToString() => Relative.Length == 0 ? Root : $"{Root}/{Relative}";
}
