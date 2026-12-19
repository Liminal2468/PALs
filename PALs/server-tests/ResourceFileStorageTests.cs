using System.Text;
using Microsoft.AspNetCore.Http;
using Palsys.Server.Data;

namespace Palsys.Server.Tests;

public sealed class ResourceFileStorageTests
{
    [Theory]
    [InlineData("Algebra_Review #2", true)]
    [InlineData("Calculus: Week 1", false)]
    [InlineData("", false)]
    public void ResourceNamesOnlyAllowSupportedCharacters(string title, bool expected) =>
        Assert.Equal(expected, ResourceMetadataRules.IsValidTitle(title));

    [Theory]
    [InlineData("public", "community")]
    [InlineData("private", "private")]
    [InlineData("unknown", "")]
    public void PublicVisibilityMapsToCommunitySchema(string value, string expected) =>
        Assert.Equal(expected, ResourceMetadataRules.NormalizeVisibility(value));

    [Fact]
    public void PdfUploadsRequirePdfSignature()
    {
        var pdf = CreateFormFile("notes.pdf", "%PDF-1.7\ncontent");
        Assert.True(ResourceFileStorage.TryDescribe(pdf, out var descriptor, out _));
        Assert.Equal("application/pdf", descriptor!.ContentType);
        Assert.Equal("notes.pdf", descriptor.OriginalFileName);

        var mismatched = CreateFormFile("notes.pdf", "not a pdf");
        Assert.False(ResourceFileStorage.TryDescribe(mismatched, out _, out var error));
        Assert.Contains("does not match", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef.pdf", true)]
    [InlineData("../0123456789abcdef0123456789abcdef.pdf", false)]
    [InlineData("0123456789abcdef0123456789abcdef.exe", false)]
    public void StorageKeysMustBeOwnedFileNames(string storageKey, bool expected) =>
        Assert.Equal(expected, ResourceFileStorage.IsValidStorageKey(storageKey));

    private static IFormFile CreateFormFile(string fileName, string contents)
    {
        var bytes = Encoding.UTF8.GetBytes(contents);
        var stream = new MemoryStream(bytes);
        return new FormFile(stream, 0, stream.Length, "File", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = "application/octet-stream",
        };
    }
}
