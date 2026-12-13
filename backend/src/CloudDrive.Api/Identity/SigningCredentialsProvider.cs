using Microsoft.IdentityModel.Tokens;

namespace CloudDrive.Api.Identity;

public sealed record SigningCredentialsProvider(RsaSecurityKey Key);
