namespace AICore.Configurations;

public static class LocalDataAccess
{
    private const UnixFileMode PrivateFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateDirectoryMode = PrivateFileMode | UnixFileMode.UserExecute;

    internal static void CreatePrivateDirectory(string path)
    {
        if (GetAttributes(path) is null)
        {
            if (OperatingSystem.IsWindows())
            {
                using var identity = WindowsIdentity.GetCurrent();
                var user = identity.User ?? throw new InvalidDataException("Local data requires a Windows user identity.");
                var security = new DirectorySecurity();
                security.SetOwner(user);
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                    AccessControlType.Allow));
                new DirectoryInfo(path).Create(security);
            }
            else
            {
                Directory.CreateDirectory(path, PrivateDirectoryMode);
            }
        }

        ValidateDirectory(path);
    }

    public static void ValidateDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        ValidateAncestors(directory);
        if (GetAttributes(path) is not { } attributes)
        {
            return;
        }

        if (!attributes.HasFlag(FileAttributes.Directory))
        {
            throw new InvalidDataException("The local data directory path must be a directory.");
        }

        EnsureOutsideRepository(directory);
        EnsurePrivate(directory, PrivateDirectoryMode);
    }

    public static void ValidateFile(string path)
    {
        if (GetAttributes(path) is not { } attributes)
        {
            return;
        }

        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
        {
            throw new InvalidDataException("Local data files must be regular files.");
        }

        EnsurePrivate(new FileInfo(path), PrivateFileMode);
    }

    public static bool IsSharingViolation(IOException exception) => OperatingSystem.IsWindows()
        ? exception.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)
        : exception.HResult == (OperatingSystem.IsLinux() ? 11 : 35);

    internal static void ValidateAncestors(DirectoryInfo root)
    {
        for (var directory = root.Parent; directory is not null; directory = directory.Parent)
        {
            if (directory.Exists)
            {
                EnsureOutsideRepository(directory);
            }
        }
    }

    private static void EnsureOutsideRepository(DirectoryInfo directory)
    {
        var gitMarker = Path.Combine(directory.FullName, ".git");
        if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint) || File.Exists(gitMarker) || Directory.Exists(gitMarker))
        {
            throw new InvalidDataException("Local data must be outside Git checkouts and reparse points.");
        }
    }

    private static FileAttributes? GetAttributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static void EnsurePrivate(FileSystemInfo entry, UnixFileMode allowed)
    {
        if (OperatingSystem.IsWindows())
        {
            EnsureWindowsPrivate(entry);
        }
        else if ((File.GetUnixFileMode(entry.FullName) & ~allowed) != 0)
        {
            throw new InvalidDataException("Local data must be accessible only to its owner.");
        }
    }

    [SupportedOSPlatform("windows")]
    private static void EnsureWindowsPrivate(FileSystemInfo entry)
    {
        const AccessControlSections ownerAndAccess = AccessControlSections.Owner | AccessControlSections.Access;
        const InheritanceFlags descendantInheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        FileSystemSecurity security = entry is DirectoryInfo directory
            ? directory.GetAccessControl(ownerAndAccess)
            : ((FileInfo)entry).GetAccessControl(ownerAndAccess);
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User;
        if (user is null || !user.Equals(security.GetOwner(typeof(SecurityIdentifier))))
        {
            throw new InvalidDataException("Local data must be owned by the current Windows user.");
        }

        var inheritance = InheritanceFlags.None;
        var ownAccess = false;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow)
            {
                if (!user.Equals(rule.IdentityReference))
                {
                    throw new InvalidDataException("Local data must be accessible only to the current Windows user.");
                }

                ownAccess |= !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly);
                if (!rule.PropagationFlags.HasFlag(PropagationFlags.NoPropagateInherit))
                {
                    inheritance |= rule.InheritanceFlags;
                }
            }
        }

        if (!ownAccess)
        {
            throw new InvalidDataException("Local data must grant access to the current Windows user.");
        }

        if (entry is DirectoryInfo && (inheritance & descendantInheritance) != descendantInheritance)
        {
            throw new InvalidDataException("Local data directories must pass private access to new files and directories.");
        }
    }
}
