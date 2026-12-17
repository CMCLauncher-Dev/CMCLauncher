namespace CMCLauncher;

public static class DesktopShortcut
{
    public static void Create()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(desktop) || string.IsNullOrEmpty(executable))
            throw new IOException("Cannot locate the desktop or CMCLauncher executable.");
        if (Path.GetFileName(executable).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            executable = Path.ChangeExtension(Environment.GetCommandLineArgs()[0], ".exe");
        if (!File.Exists(executable))
            throw new FileNotFoundException(null, executable);

        CreateLink(desktop, executable);
    }

    internal static void CreateLink(string desktop, string executable)
    {
        var target = Path.Combine(desktop, "CMCLauncher.lnk");
        if (File.Exists(target))
            return;

        // Publish only a complete link and never overwrite a user-customized shortcut.
        var temporary = Path.Combine(desktop, $"{Guid.NewGuid():N}.lnk");
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
            dynamic link = shell.CreateShortcut(temporary);
            link.TargetPath = executable;
            link.WorkingDirectory = Path.GetDirectoryName(executable);
            link.Save();
            File.Move(temporary, target);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
