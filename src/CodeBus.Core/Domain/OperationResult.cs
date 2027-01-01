namespace CodeBus.Core.Domain;

/// <summary>نتيجة عملية: نجاح أو فشل برسالة عربية واضحة للمستخدم.</summary>
public class OperationResult
{
    public bool Succeeded { get; protected init; }
    public string Error { get; protected init; } = string.Empty;
    public string Code { get; protected init; } = string.Empty;

    public static OperationResult Ok() => new() { Succeeded = true };
    public static OperationResult Fail(string error, string code = "error") => new() { Succeeded = false, Error = error, Code = code };
}

public class OperationResult<T> : OperationResult
{
    public T? Value { get; private init; }

    public static OperationResult<T> Ok(T value) => new() { Succeeded = true, Value = value };
    public static new OperationResult<T> Fail(string error, string code = "error") => new() { Succeeded = false, Error = error, Code = code };
}
