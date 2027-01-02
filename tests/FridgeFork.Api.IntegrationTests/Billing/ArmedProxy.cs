using System.Reflection;
using System.Runtime.ExceptionServices;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>A member of a wrapped service that throws while it is armed.</summary>
public sealed class Fault
{
    private volatile string? _member;
    private Func<Exception> _exception = () => new InvalidOperationException("Injected failure (test).");

    /// <summary>How often an armed member was called.</summary>
    public int Fired { get; private set; }

    public void Arm(string member, Func<Exception>? exception = null)
    {
        Fired = 0;
        _exception = exception ?? _exception;
        _member = member;
    }

    public void Disarm() => _member = null;

    internal void Check(string member)
    {
        if (_member == member)
        {
            Fired++;
            throw _exception();
        }
    }
}

/// <summary>Forwards every call of <c>T</c> to the real service, except the armed one.</summary>
public class ArmedProxy : DispatchProxy
{
    private object _inner = null!;
    private Fault _fault = null!;

    public static T Wrap<T>(T inner, Fault fault)
        where T : class
    {
        var proxy = Create<T, ArmedProxy>();
        var self = (ArmedProxy)(object)proxy;
        self._inner = inner;
        self._fault = fault;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        _fault.Check(targetMethod.Name);
        try
        {
            return targetMethod.Invoke(_inner, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}
