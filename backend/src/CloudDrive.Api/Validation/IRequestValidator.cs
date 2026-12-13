namespace CloudDrive.Api.Validation;

public interface IRequestValidator<in TRequest>
{
    void Validate(TRequest request);
}
