using System.Net.Mail;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace CloudDrive.Infrastructure.Persistence;

public sealed class EmailMessage
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Recipient { get; set; } = "";
    public string Subject { get; set; } = "";
    public string ProtectedBody { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? SentAt { get; set; }
}
public sealed class EmailSender(AppDbContext db, IDataProtectionProvider protection, IConfiguration configuration)
{
    private readonly IDataProtector protector = protection.CreateProtector("CloudDrive.Email.v1");
    public void Enqueue(string email, string subject, string body) => db.Set<EmailMessage>().Add(new()
        { Recipient = email, Subject = subject, ProtectedBody = protector.Protect(body) });
    public async Task SendPendingAsync(CancellationToken ct)
    {
        var pending = await db.Set<EmailMessage>().Where(x => x.SentAt == null).OrderBy(x => x.CreatedAt).Take(5).ToListAsync(ct);
        foreach (var email in pending)
        {
            if (email.CreatedAt.AddDays(1) > DateTimeOffset.UtcNow)
            {
                using var smtp = new SmtpClient(configuration["Email:Host"] ?? "localhost", configuration.GetValue("Email:Port", 1025));
                using var message = new MailMessage(configuration["Email:From"] ?? "noreply@clouddrive.local", email.Recipient, email.Subject, protector.Unprotect(email.ProtectedBody));
                await smtp.SendMailAsync(message, ct);
            }
            email.SentAt = DateTimeOffset.UtcNow; email.ProtectedBody = "";
            await db.SaveChangesAsync(ct);
        }
    }
}
