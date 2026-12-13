namespace CloudDrive.Application;

public static class PartLayout
{
    public static void Validate(long size, long partSize, IReadOnlyList<PartReceipt> parts)
    {
        var count = (size + partSize - 1) / partSize;
        if (parts.Count != count) throw new Domain.Common.RuleException("incomplete_upload", "Some parts are missing.");
        for (var i = 0; i < parts.Count; i++)
            if (parts[i].PartNumber != i + 1 || parts[i].SizeBytes != Math.Min(partSize, size - i * partSize))
                throw new Domain.Common.RuleException("invalid_part_layout", "Uploaded part lengths do not match the reserved file size.", 422);
    }
}
