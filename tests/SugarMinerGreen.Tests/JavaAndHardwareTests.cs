using SugarMinerGreen.Core.Models;
using SugarMinerGreen.Infrastructure.Loaders;
using SugarMinerGreen.Infrastructure.SystemDetection;
using Xunit;

namespace SugarMinerGreen.Tests;

public sealed class JavaAndHardwareTests
{
    [Fact]
    public void ParseJavaOutput_ParsesLegacyJava8AndModernJava21()
    {
        const string java8Out = """
            Property settings:
                java.vendor = Temurin
                java.version = 1.8.0_412
                sun.arch.data.model = 64
            openjdk version "1.8.0_412"
            """;

        var parsed8 = JavaVersionParser.ParseJavaOutput(java8Out);
        Assert.True(parsed8.Success);
        Assert.Equal(8, parsed8.MajorVersion);
        Assert.Equal("Temurin", parsed8.Vendor);
        Assert.True(parsed8.Is64Bit);

        const string java21Out = """
            Property settings:
                java.vendor = Eclipse Adoptium
                java.version = 21.0.5
                os.arch = amd64
            openjdk version "21.0.5" 2024-10-15 LTS
            """;

        var parsed21 = JavaVersionParser.ParseJavaOutput(java21Out);
        Assert.True(parsed21.Success);
        Assert.Equal(21, parsed21.MajorVersion);
        Assert.True(parsed21.Is64Bit);
    }

    [Fact]
    public void ResolveRequirement_PrioritizesOfficialMetadataOverHeuristic()
    {
        var instance = new GameInstance
        {
            MinecraftVersion = "1.16.5",
            LoaderType = ModLoaderType.Vanilla,
            OfficialJavaMajorVersion = 25
        };

        var req = JavaVersionParser.ResolveRequirement(instance);
        Assert.True(req.IsFromOfficialMetadata);
        Assert.Equal(25, req.RequiredMajorVersion);
    }

    [Fact]
    public void HardwareDetector_CalculatesSafeMemoryAndFlagsUnsafeManualValues()
    {
        var detector = new HardwareDetectorService();
        var hw = new HardwareInfo
        {
            TotalMemoryMb = 16384,
            AvailableMemoryMb = 9000
        };

        var vanillaRec = detector.CalculateMemoryRecommendation(hw, ModLoaderType.Vanilla);
        var fabricRec = detector.CalculateMemoryRecommendation(hw, ModLoaderType.Fabric);

        Assert.Equal(4096, vanillaRec.RecommendedMaxMb);
        Assert.Equal(6144, fabricRec.RecommendedMaxMb);
        Assert.True(fabricRec.SafeCeilingMb <= 12288);

        var unsafeHigh = detector.ValidateManualMemory(1024, 15000, hw, null);
        Assert.Equal(MemorySafetyLevel.Danger, unsafeHigh.Level);

        var unsafeLow = detector.ValidateManualMemory(256, 512, hw, null);
        Assert.Equal(MemorySafetyLevel.Danger, unsafeLow.Level);

        var safe = detector.ValidateManualMemory(1024, 4096, hw, null);
        Assert.Equal(MemorySafetyLevel.Safe, safe.Level);
    }

    [Fact]
    public void ForbricCatalog_RejectsUnsupportedVersionsAndAllowsVerified26_2()
    {
        var service = new ForbricCatalogService();
        var supportInfo = new ForbricSupportInfo(
            IsVerifiedOnline: false,
            OfficialRepositoryUrl: ForbricCatalogService.OfficialRepositoryUrl,
            LatestTag: null,
            SupportedMinecraftVersions: ["26.2"],
            RequiredJavaMajor: 21,
            IsExperimental: true,
            SummaryText: "Baseline");

        var reject = service.CheckCompatibility("1.20.1", supportInfo);
        Assert.False(reject.IsAllowed);

        var allow = service.CheckCompatibility("26.2", supportInfo);
        Assert.True(allow.IsAllowed);
    }
}
