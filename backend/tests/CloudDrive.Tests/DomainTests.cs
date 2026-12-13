using CloudDrive.Domain.Common;
using CloudDrive.Application;
using Xunit;

namespace CloudDrive.Tests;

public sealed class DomainTests
{
    [Theory]
    [InlineData("../secret")]
    [InlineData("folder\\file")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(" ")]
    [InlineData("file\0name")]
    public void NamesRejectPathsAndControlCharacters(string value) => Assert.Throws<RuleException>(() => Rules.FileName(value));
    [Fact]
    public void NamesNormalizeCanonicalUnicodeAndCase() => Assert.Equal(Rules.Normalize("é.txt"), Rules.Normalize("e\u0301.TXT"));
    [Fact]
    public void FileNamesUseUtf8ByteLimit() => Assert.Throws<RuleException>(() => Rules.FileName(new string('界', 100)));
    [Fact]
    public void ReservationsIncludeAlreadyReservedBytes() => Assert.Throws<RuleException>(() => Rules.Reserve(2, 8, 20, 11));
    [Fact]
    public void QuotaArithmeticCannotOverflow() => Assert.Throws<RuleException>(() => Rules.Reserve(long.MaxValue - 10, 5, long.MaxValue, 6));
    [Fact]
    public void ExactQuotaBoundarySucceeds() => Rules.Reserve(2, 8, 20, 10);
    [Fact]
    public void TwelveGibibytesHas192FixedParts() => Assert.Equal(192, 12L * 1024 * 1024 * 1024 / Rules.PartSize(12L * 1024 * 1024 * 1024));
    [Fact]
    public void MaximumSizeIsEnforcedWithoutAllocatingFile() => Assert.Throws<RuleException>(() => Rules.PartSize(101L * 1024 * 1024 * 1024));
    [Fact]
    public void MissingAndStalePreconditionsAreDifferent()
    {
        Assert.Equal(428, Assert.Throws<RuleException>(() => Rules.Revision(2, null)).Status);
        Assert.Equal(412, Assert.Throws<RuleException>(() => Rules.Revision(2, 1)).Status);
    }
    [Fact]
    public void MultipartLayoutRejectsWrongLastPart() => Assert.Throws<RuleException>(() => PartLayout.Validate(12, 8, [new(1, 8, "a"), new(2, 5, "b")]));
    [Fact]
    public void MultipartLayoutRejectsHoles() => Assert.Throws<RuleException>(() => PartLayout.Validate(12, 8, [new(1, 8, "a"), new(3, 4, "b")]));
    [Fact]
    public void EmptyAndValidMultipartLayoutsSucceed()
    {
        PartLayout.Validate(0, 8, []); PartLayout.Validate(12, 8, [new(1, 8, "a"), new(2, 4, "b")]);
    }
    [Fact]
    public void DomainAndApplicationDoNotReferenceInfrastructure()
    {
        Assert.DoesNotContain(typeof(Rules).Assembly.GetReferencedAssemblies(), a => a.Name!.Contains("EntityFramework") || a.Name.Contains("AspNetCore"));
        Assert.DoesNotContain(typeof(UploadCoordinator).Assembly.GetReferencedAssemblies(), a => a.Name!.Contains("Infrastructure") || a.Name.Contains("EntityFramework"));
    }
}
