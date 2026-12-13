namespace CloudDrive.Domain.Models.Storage;

public enum UploadState { Initiating, Uploading, Completing, Verifying, Ready, Conflict, Rejected, AbortPending, Aborted }
