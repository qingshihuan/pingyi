namespace PingYi.Infrastructure;

public sealed class AppDataPaths
{
    public AppDataPaths()
    {
        (ConfigDirectory, DataDirectory) = ResolveDirectories();
        var modelOverride = Environment.GetEnvironmentVariable("PINGYI_MODEL_DIR");
        ModelDirectory = string.IsNullOrWhiteSpace(modelOverride)
            ? Path.Combine(DataDirectory, "models")
            : Path.GetFullPath(modelOverride);
        ManagedModelDirectory = Path.Combine(ModelDirectory, "managed-vlm");
        var llamaRuntimeOverride = Environment.GetEnvironmentVariable("PINGYI_LLAMA_RUNTIME_DIR");
        LlamaRuntimeDirectory = string.IsNullOrWhiteSpace(llamaRuntimeOverride)
            ? Path.Combine(AppContext.BaseDirectory, "llama-runtime")
            : Path.GetFullPath(llamaRuntimeOverride);
        Directory.CreateDirectory(ConfigDirectory);
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(ModelDirectory);
        Directory.CreateDirectory(ManagedModelDirectory);
    }

    internal static (string Config, string Data) ResolveDirectories()
    {
        var custom = Environment.GetEnvironmentVariable("PINGYI_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(custom)) return (Path.GetFullPath(custom), Path.GetFullPath(custom));
        if (OperatingSystem.IsWindows())
        {
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                AppEdition.DataDirectoryName);
            return (local, local);
        }
        static string Location(string key, string fallback)
        {
            var path = Environment.GetEnvironmentVariable(key);
            if (string.IsNullOrWhiteSpace(path))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), fallback);
            return Path.Combine(path, AppEdition.LinuxDataDirectoryName);
        }
        return (Location("XDG_CONFIG_HOME", ".config"), Location("XDG_DATA_HOME", ".local/share"));
    }

    public string ConfigDirectory { get; }
    public string DataDirectory { get; }
    public string ModelDirectory { get; }
    public string ManagedModelDirectory { get; }
    public string LlamaRuntimeDirectory { get; }
    public string SettingsFile => Path.Combine(ConfigDirectory, "settings.json");
    public string SecretsDirectory => Path.Combine(ConfigDirectory, "secrets");
}
