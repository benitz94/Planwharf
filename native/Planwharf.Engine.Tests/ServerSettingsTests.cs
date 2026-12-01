using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class ServerSettingsTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _planFile;

    public ServerSettingsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"planwharf-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _planFile = Path.Combine(_tempDir, "plan.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public async Task AssertFolderAsync_allows_null_empty_and_existing_directory()
    {
        await ServerSettings.AssertFolderAsync(null);
        await ServerSettings.AssertFolderAsync("");
        await ServerSettings.AssertFolderAsync(_tempDir);
    }

    [Fact]
    public async Task AssertFolderAsync_throws_400_for_missing_folder_or_file()
    {
        var missing = Path.Combine(_tempDir, "does-not-exist");
        var ex1 = await Assert.ThrowsAsync<ServerSettingsException>(() => ServerSettings.AssertFolderAsync(missing));
        Assert.Equal(400, ex1.StatusCode);
        Assert.Equal("Folder not found.", ex1.Message);

        var filePath = Path.Combine(_tempDir, "file.txt");
        await File.WriteAllTextAsync(filePath, "hi");
        var ex2 = await Assert.ThrowsAsync<ServerSettingsException>(() => ServerSettings.AssertFolderAsync(filePath));
        Assert.Equal(400, ex2.StatusCode);
    }

    [Fact]
    public async Task ReadSettingsAsync_returns_defaults_when_missing()
    {
        var settings = await ServerSettings.ReadSettingsAsync(_planFile);
        Assert.Equal("", settings.ProjectsRoot);
        Assert.False(settings.KeepWorkPlan);
    }

    [Fact]
    public async Task ReadSettingsAsync_parses_valid_settings_and_strict_keepWorkPlan()
    {
        await File.WriteAllTextAsync(
            ServerSettings.SettingsFilePath(_planFile),
            """{"projectsRoot":"C:\\Projects","keepWorkPlan":true}""");
        var settings = await ServerSettings.ReadSettingsAsync(_planFile);
        Assert.Equal("C:\\Projects", settings.ProjectsRoot);
        Assert.True(settings.KeepWorkPlan);

        await File.WriteAllTextAsync(
            ServerSettings.SettingsFilePath(_planFile),
            """{"projectsRoot":"","keepWorkPlan":"yes"}""");
        var settings2 = await ServerSettings.ReadSettingsAsync(_planFile);
        Assert.Equal("", settings2.ProjectsRoot);
        Assert.False(settings2.KeepWorkPlan);
    }

    [Fact]
    public async Task ReadSettingsAsync_throws_on_invalid_projectsRoot()
    {
        await File.WriteAllTextAsync(
            ServerSettings.SettingsFilePath(_planFile),
            """{"projectsRoot":123}""");
        await Assert.ThrowsAsync<InvalidOperationException>(() => ServerSettings.ReadSettingsAsync(_planFile));
    }

    [Fact]
    public void ReadKeepWorkPlan_handles_missing_corrupt_and_valid_files()
    {
        Assert.False(ServerSettings.ReadKeepWorkPlan(_planFile));

        File.WriteAllText(ServerSettings.SettingsFilePath(_planFile), "{not json");
        Assert.False(ServerSettings.ReadKeepWorkPlan(_planFile));

        File.WriteAllText(ServerSettings.SettingsFilePath(_planFile), """{"projectsRoot":"","keepWorkPlan":true}""");
        Assert.True(ServerSettings.ReadKeepWorkPlan(_planFile));
    }

    [Fact]
    public async Task SetProjectsRootAsync_validates_input_and_preserves_keepWorkPlan()
    {
        Task NoopWrite(string path, JsonNode node, CancellationToken ct) =>
            File.WriteAllTextAsync(path, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), ct);

        var exNull = await Assert.ThrowsAsync<ServerSettingsException>(() =>
            ServerSettings.SetProjectsRootAsync(_planFile, null, NoopWrite));
        Assert.Equal(400, exNull.StatusCode);

        var exLong = await Assert.ThrowsAsync<ServerSettingsException>(() =>
            ServerSettings.SetProjectsRootAsync(_planFile, new string('a', 501), NoopWrite));
        Assert.Equal(400, exLong.StatusCode);

        var exRel = await Assert.ThrowsAsync<ServerSettingsException>(() =>
            ServerSettings.SetProjectsRootAsync(_planFile, "relative/path", NoopWrite));
        Assert.Equal(400, exRel.StatusCode);

        await File.WriteAllTextAsync(
            ServerSettings.SettingsFilePath(_planFile),
            """{"projectsRoot":"","keepWorkPlan":true}""");

        var rootDir = Path.Combine(_tempDir, "projects");
        Directory.CreateDirectory(rootDir);

        var saved = await ServerSettings.SetProjectsRootAsync(_planFile, $"  {rootDir}  ", NoopWrite);
        Assert.Equal(Path.GetFullPath(rootDir), saved.ProjectsRoot);
        Assert.True(saved.KeepWorkPlan);

        var reread = await ServerSettings.ReadSettingsAsync(_planFile);
        Assert.Equal(Path.GetFullPath(rootDir), reread.ProjectsRoot);
        Assert.True(reread.KeepWorkPlan);

        var cleared = await ServerSettings.SetProjectsRootAsync(_planFile, "   ", NoopWrite);
        Assert.Equal("", cleared.ProjectsRoot);
        Assert.True(cleared.KeepWorkPlan);
    }

    [Fact]
    public async Task CreateProjectFolderAsync_requires_projectsRoot_and_sanitizes_names()
    {
        var exNoRoot = await Assert.ThrowsAsync<ServerSettingsException>(() =>
            ServerSettings.CreateProjectFolderAsync(_planFile, "My App"));
        Assert.Equal(400, exNoRoot.StatusCode);

        var rootDir = Path.Combine(_tempDir, "projects");
        Directory.CreateDirectory(rootDir);
        await File.WriteAllTextAsync(
            ServerSettings.SettingsFilePath(_planFile),
            JsonSerializer.Serialize(new { projectsRoot = rootDir, keepWorkPlan = false }));

        var folder1 = await ServerSettings.CreateProjectFolderAsync(_planFile, "  My:Bad/Name*?.. ");
        Assert.True(Directory.Exists(folder1));
        Assert.Equal(Path.Combine(rootDir, "My-Bad-Name--"), folder1);

        var folder2 = await ServerSettings.CreateProjectFolderAsync(_planFile, "My:Bad/Name*?.. ");
        Assert.True(Directory.Exists(folder2));
        Assert.Equal(Path.Combine(rootDir, "My-Bad-Name---2"), folder2);

        var reserved = await ServerSettings.CreateProjectFolderAsync(_planFile, "con.txt");
        Assert.True(Directory.Exists(reserved));
        Assert.Equal(Path.Combine(rootDir, "Project-con.txt"), reserved);

        var exInvalid = await Assert.ThrowsAsync<ServerSettingsException>(() =>
            ServerSettings.CreateProjectFolderAsync(_planFile, "..."));
        Assert.Equal(400, exInvalid.StatusCode);
    }

    [Fact]
    public async Task CreateProjectFolderAsync_throws_409_after_1000_collisions()
    {
        var rootDir = Path.Combine(_tempDir, "projects-full");
        Directory.CreateDirectory(rootDir);
        await File.WriteAllTextAsync(
            ServerSettings.SettingsFilePath(_planFile),
            JsonSerializer.Serialize(new { projectsRoot = rootDir, keepWorkPlan = false }));

        for (var n = 1; n <= 1000; n++)
        {
            var name = n == 1 ? "dup" : $"dup-{n}";
            Directory.CreateDirectory(Path.Combine(rootDir, name));
        }

        var ex = await Assert.ThrowsAsync<ServerSettingsException>(() =>
            ServerSettings.CreateProjectFolderAsync(_planFile, "dup"));
        Assert.Equal(409, ex.StatusCode);
        Assert.Equal("Too many folders with this project name.", ex.Message);
    }
}
