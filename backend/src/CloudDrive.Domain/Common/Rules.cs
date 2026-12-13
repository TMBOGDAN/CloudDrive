using System.Text;

namespace CloudDrive.Domain.Common;

public sealed class RuleException(string code, string message, int status = 409) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}

public static class Rules
{
    public static string FileName(string name)
    {
        if (name is null) throw new RuleException("invalid_name", "A name is required.", 400);
        name = name.Trim().Normalize(NormalizationForm.FormC);
        if (name.Length is 0 or > 255 || name is "." or ".." ||
            name.Any(c => char.IsControl(c) || c is '/' or '\\') || Encoding.UTF8.GetByteCount(name) > 255)
            throw new RuleException("invalid_name", "Use a name of 1–255 UTF-8 bytes without slashes or control characters.", 400);
        return name;
    }
    public static string Normalize(string name) => FileName(name).ToUpperInvariant();
    public static void Reserve(long used, long reserved, long limit, long size)
    {
        if (size < 0 || size > limit || used < 0 || reserved < 0 || used > limit - reserved || size > limit - used - reserved)
            throw new RuleException("quota_exceeded", "There is not enough unreserved storage for this operation.");
    }
    public static long PartSize(long bytes)
    {
        if (bytes < 0 || bytes > 100L * 1024 * 1024 * 1024) throw new RuleException("file_size_limit", "Maximum file size is 100 GiB.", 413);
        long part = 64L * 1024 * 1024;
        while (bytes > part * 10000) part *= 2;
        return part;
    }
    public static void Revision(long actual, long? expected)
    {
        if (expected is null) throw new RuleException("precondition_required", "Supply the resource ETag in If-Match.", 428);
        if (actual != expected) throw new RuleException("revision_conflict", "This item changed. Reload before trying again.", 412);
    }
}
