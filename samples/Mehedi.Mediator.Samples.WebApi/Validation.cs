namespace Mehedi.Mediator.Samples.WebApi;

/// <summary>Validates one request type. A real app would typically adapt FluentValidation here.</summary>
public interface IValidator<in TRequest>
{
    IEnumerable<(string Property, string Error)> Validate(TRequest request);
}

public sealed class ValidationFailedException(IDictionary<string, string[]> errors)
    : Exception("One or more validation errors occurred.")
{
    public IDictionary<string, string[]> Errors { get; } = errors;
}

/// <summary>Runs every validator for the request before the handler, and stops the pipeline on failure.</summary>
public sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var errors = validators
            .SelectMany(v => v.Validate(request))
            .GroupBy(e => e.Property, e => e.Error)
            .ToDictionary(g => g.Key, g => g.ToArray());

        return errors.Count == 0 ? next() : throw new ValidationFailedException(errors);
    }
}

public sealed class CreateTodoValidator : IValidator<CreateTodo>
{
    public const int MaxTitleLength = 100;

    public IEnumerable<(string Property, string Error)> Validate(CreateTodo request)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            yield return (nameof(CreateTodo.Title), "Title is required.");
        }
        else if (request.Title.Length > MaxTitleLength)
        {
            yield return (nameof(CreateTodo.Title), $"Title must be at most {MaxTitleLength} characters.");
        }
    }
}
