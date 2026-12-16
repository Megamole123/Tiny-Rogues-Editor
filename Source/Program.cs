namespace TinyRoguesEditor;

static class Program
{
    const string DefaultGameFolder = @"C:\Program Files (x86)\Steam\steamapps\common\Tiny Rogues";

    [STAThread]
    static void Main(string[] args)
    {
        // The code reader prints a lot of technical messages; hide them.
        Console.SetOut(TextWriter.Null);
        ApplicationConfiguration.Initialize();

        string? folder = FindGameFolder();
        if (folder == null) return;
        var form = new MainForm(folder);
        // Testing aid: "--snapshot <png> <category> <item>" draws the window to a picture and closes.
        if (args.Length >= 4 && args[0] == "--snapshot") form.SnapshotOnLoad = (args[1], args[2], args[3]);
        Application.Run(form);
    }

    static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TinyRoguesEditor", "gamefolder.txt");

    static bool IsGameFolder(string? f) => !string.IsNullOrWhiteSpace(f) && File.Exists(Path.Combine(f, "Tiny Rogues_Data", "resources.assets"));

    static string? FindGameFolder()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                var saved = File.ReadAllText(SettingsFile).Trim();
                if (IsGameFolder(saved)) return saved;
            }
        }
        catch { }
        if (IsGameFolder(DefaultGameFolder)) return DefaultGameFolder;

        MessageBox.Show("Please choose the folder where Tiny Rogues is installed (the folder that contains \"Tiny Rogues.exe\").", "Find Tiny Rogues");
        using var dlg = new FolderBrowserDialog { Description = "Choose the Tiny Rogues folder", UseDescriptionForTitle = true };
        while (dlg.ShowDialog() == DialogResult.OK)
        {
            if (IsGameFolder(dlg.SelectedPath))
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
                    File.WriteAllText(SettingsFile, dlg.SelectedPath);
                }
                catch { }
                return dlg.SelectedPath;
            }
            MessageBox.Show("That folder doesn't look like Tiny Rogues. Pick the folder containing \"Tiny Rogues.exe\".", "Not the right folder");
        }
        return null;
    }
}
