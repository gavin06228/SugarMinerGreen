using System.Text.Json;
using SugarMinerGreen.Core.Models;
using SugarMinerGreen.Infrastructure.Diagnostics;
using SugarMinerGreen.Infrastructure.Loaders;
using SugarMinerGreen.Infrastructure.Minecraft;
using Xunit;

namespace SugarMinerGreen.Tests;

public sealed class Stage4LauncherTests : IDisposable
{
    private readonly string _tempRoot;

    public Stage4LauncherTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "SugarMinerGreenStage4Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void RuleEvaluator_EvaluatesWindowsAndFeatureRulesProperly()
    {
        using var allowWinDoc = JsonDocument.Parse("""
            {
              "rules": [
                { "action": "allow", "os": { "name": "windows" } }
              ]
            }
            """);
        Assert.True(RuleEvaluator.IsAllowed(allowWinDoc.RootElement));

        using var disallowLinuxOnlyDoc = JsonDocument.Parse("""
            {
              "rules": [
                { "action": "allow", "os": { "name": "linux" } }
              ]
            }
            """);
        Assert.False(RuleEvaluator.IsAllowed(disallowLinuxOnlyDoc.RootElement));

        using var demoRuleDoc = JsonDocument.Parse("""
            {
              "rules": [
                { "action": "allow", "features": { "is_demo_user": true } }
              ]
            }
            """);
        Assert.False(RuleEvaluator.IsAllowed(demoRuleDoc.RootElement));
    }

    [Fact]
    public void VersionProfileResolver_MergesParentAndChildLoaderProfiles()
    {
        var versionsDir = Path.Combine(_tempRoot, "versions");
        Directory.CreateDirectory(Path.Combine(versionsDir, "1.21.4"));
        Directory.CreateDirectory(Path.Combine(versionsDir, "fabric-1.21.4"));

        File.WriteAllText(Path.Combine(versionsDir, "1.21.4", "1.21.4.json"), """
            {
              "id": "1.21.4",
              "type": "release",
              "mainClass": "net.minecraft.client.main.Main",
              "javaVersion": { "majorVersion": 21 },
              "assetIndex": { "id": "19", "url": "https://example.invalid/19.json", "sha1": "abc" },
              "downloads": { "client": { "url": "https://example.invalid/client.jar", "sha1": "def" } },
              "libraries": [
                {
                  "name": "org.ow2.asm:asm:9.6",
                  "downloads": { "artifact": { "path": "org/ow2/asm/asm/9.6/asm-9.6.jar", "url": "https://example.invalid/asm-9.6.jar", "sha1": "111" } }
                }
              ],
              "arguments": {
                "jvm": ["-Djava.library.path=${natives_directory}", "-cp", "${classpath}"],
                "game": ["--username", "${auth_player_name}", "--version", "${version_name}"]
              }
            }
            """);

        File.WriteAllText(Path.Combine(versionsDir, "fabric-1.21.4", "fabric-1.21.4.json"), """
            {
              "id": "fabric-1.21.4",
              "inheritsFrom": "1.21.4",
              "mainClass": "net.fabricmc.loader.impl.launch.knot.KnotClient",
              "libraries": [
                { "name": "org.ow2.asm:asm:9.7", "url": "https://maven.fabricmc.net/" },
                { "name": "net.fabricmc:fabric-loader:0.16.10", "url": "https://maven.fabricmc.net/" }
              ],
              "arguments": {
                "jvm": ["-DFabricMcEmu=net.minecraft.client.main.Main"],
                "game": []
              }
            }
            """);

        var resolved = VersionProfileResolver.Resolve(versionsDir, "fabric-1.21.4");

        Assert.Equal("net.fabricmc.loader.impl.launch.knot.KnotClient", resolved.MainClass);
        Assert.Equal("1.21.4", resolved.BaseVersionId);
        Assert.Equal(21, resolved.OfficialJavaMajorVersion);
        Assert.Equal("19", resolved.AssetIndexId);
        // Child ASM 9.7 must override parent ASM 9.6
        Assert.Equal(2, resolved.Libraries.Count);
        Assert.Contains(resolved.Libraries, l => l.RelativePath == "org/ow2/asm/asm/9.7/asm-9.7.jar");
        Assert.Contains("-DFabricMcEmu=net.minecraft.client.main.Main", resolved.JvmArguments);
    }

    [Fact]
    public void NeoForgePrefixAndOfflineUuid_ProduceExpectedFormats()
    {
        Assert.Equal("21.4.", ModLoaderInstallerService.GetNeoForgeVersionPrefix("1.21.4"));
        Assert.Equal("20.4.", ModLoaderInstallerService.GetNeoForgeVersionPrefix("1.20.4"));
        Assert.Equal("26.3.", ModLoaderInstallerService.GetNeoForgeVersionPrefix("26.3"));

        var account = LaunchAccount.CreateOfflineTest("Steve");
        Assert.Equal(32, account.Uuid.Length);
        Assert.Equal(account.Uuid, LaunchAccount.CreateOfflineTest("Steve").Uuid);
    }

    [Fact]
    public void CrashAnalyzer_IdentifiesOomAndJavaMismatch()
    {
        var analyzer = new CrashAnalyzerService();

        var oom = analyzer.Analyze(-1, ["java.lang.OutOfMemoryError: Java heap space"], _tempRoot);
        Assert.Contains("Out of Memory", oom.SummaryTitle, StringComparison.OrdinalIgnoreCase);

        var javaErr = analyzer.Analyze(1, ["java.lang.UnsupportedClassVersionError: class file version 65.0"], _tempRoot);
        Assert.Contains("Java Version", javaErr.SummaryTitle, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void VersionProfileResolver_FiltersX86AndArm64NativesOnX64AndKeepsModernNativesOnClasspath()
    {
        var versionsDir = Path.Combine(_tempRoot, "versions");
        Directory.CreateDirectory(Path.Combine(versionsDir, "26.2"));

        File.WriteAllText(Path.Combine(versionsDir, "26.2", "26.2.json"), """
            {
              "id": "26.2",
              "type": "release",
              "mainClass": "net.minecraft.client.main.Main",
              "libraries": [
                {
                  "name": "org.lwjgl:lwjgl:3.4.1:natives-windows",
                  "rules": [{ "action": "allow", "os": { "name": "windows" } }],
                  "downloads": { "artifact": { "path": "org/lwjgl/lwjgl/3.4.1/lwjgl-3.4.1-natives-windows.jar", "url": "https://example.invalid/win.jar", "sha1": "111" } }
                },
                {
                  "name": "org.lwjgl:lwjgl:3.4.1:natives-windows-arm64",
                  "rules": [{ "action": "allow", "os": { "name": "windows" } }],
                  "downloads": { "artifact": { "path": "org/lwjgl/lwjgl/3.4.1/lwjgl-3.4.1-natives-windows-arm64.jar", "url": "https://example.invalid/arm64.jar", "sha1": "222" } }
                },
                {
                  "name": "org.lwjgl:lwjgl:3.4.1:natives-windows-x86",
                  "rules": [{ "action": "allow", "os": { "name": "windows" } }],
                  "downloads": { "artifact": { "path": "org/lwjgl/lwjgl/3.4.1/lwjgl-3.4.1-natives-windows-x86.jar", "url": "https://example.invalid/x86.jar", "sha1": "333" } }
                },
                {
                  "name": "org.lwjgl:lwjgl:3.4.1:unsafe",
                  "downloads": { "artifact": { "path": "org/lwjgl/lwjgl/3.4.1/lwjgl-3.4.1-unsafe.jar", "url": "https://example.invalid/unsafe.jar", "sha1": "444" } }
                }
              ]
            }
            """);

        var resolved = VersionProfileResolver.Resolve(versionsDir, "26.2");

        Assert.Contains(resolved.Libraries, l => l.RelativePath.EndsWith("natives-windows.jar") && l.IncludeOnClasspath && l.IsNative);
        Assert.Contains(resolved.Libraries, l => l.RelativePath.EndsWith("unsafe.jar") && l.IncludeOnClasspath);
        Assert.DoesNotContain(resolved.Libraries, l => l.RelativePath.EndsWith("natives-windows-x86.jar"));
        Assert.DoesNotContain(resolved.Libraries, l => l.RelativePath.EndsWith("natives-windows-arm64.jar"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }
}
