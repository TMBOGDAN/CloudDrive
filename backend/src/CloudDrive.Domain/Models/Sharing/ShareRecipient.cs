namespace CloudDrive.Domain.Models.Sharing;

public sealed class ShareRecipient
{
    public Guid ShareId { get; set; }
    public Guid UserId { get; set; }
}
