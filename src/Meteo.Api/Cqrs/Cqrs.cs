using System.Collections.Concurrent;
using System.Reflection;

namespace Meteo.Api.Cqrs;

/// <summary>A request that only reads state and returns <typeparamref name="TResult"/>.</summary>
public interface IQuery<TResult>;

/// <summary>A request that changes state.</summary>
public interface ICommand;

/// <summary>A request that changes state and reports an outcome (e.g. the created item or a login result).</summary>
public interface ICommand<TResult>;

public interface IQueryHandler<in TQuery, TResult> where TQuery : IQuery<TResult>
{
    Task<TResult> HandleAsync(TQuery query, CancellationToken ct);
}

public interface ICommandHandler<in TCommand> where TCommand : ICommand
{
    Task HandleAsync(TCommand command, CancellationToken ct);
}

public interface ICommandHandler<in TCommand, TResult> where TCommand : ICommand<TResult>
{
    Task<TResult> HandleAsync(TCommand command, CancellationToken ct);
}

/// <summary>Routes queries and commands to their handlers (resolved from DI).</summary>
public interface IDispatcher
{
    Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default);
    Task SendAsync(ICommand command, CancellationToken ct = default);
    Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default);
}

internal sealed class Dispatcher(IServiceProvider services) : IDispatcher
{
    private static readonly ConcurrentDictionary<Type, object> Wrappers = new();

    public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default)
    {
        var wrapper = (QueryWrapper<TResult>)Wrappers.GetOrAdd(query.GetType(), t =>
            Activator.CreateInstance(typeof(QueryWrapper<,>).MakeGenericType(t, typeof(TResult)))!);
        return wrapper.HandleAsync(query, services, ct);
    }

    public Task SendAsync(ICommand command, CancellationToken ct = default)
    {
        var wrapper = (CommandWrapper)Wrappers.GetOrAdd(command.GetType(), t =>
            Activator.CreateInstance(typeof(CommandWrapper<>).MakeGenericType(t))!);
        return wrapper.HandleAsync(command, services, ct);
    }

    public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default)
    {
        var wrapper = (ResultCommandWrapper<TResult>)Wrappers.GetOrAdd(command.GetType(), t =>
            Activator.CreateInstance(typeof(ResultCommandWrapper<,>).MakeGenericType(t, typeof(TResult)))!);
        return wrapper.HandleAsync(command, services, ct);
    }

    private abstract class QueryWrapper<TResult>
    {
        public abstract Task<TResult> HandleAsync(IQuery<TResult> query, IServiceProvider sp, CancellationToken ct);
    }

    private sealed class QueryWrapper<TQuery, TResult> : QueryWrapper<TResult> where TQuery : IQuery<TResult>
    {
        public override Task<TResult> HandleAsync(IQuery<TResult> query, IServiceProvider sp, CancellationToken ct) =>
            sp.GetRequiredService<IQueryHandler<TQuery, TResult>>().HandleAsync((TQuery)query, ct);
    }

    private abstract class CommandWrapper
    {
        public abstract Task HandleAsync(ICommand command, IServiceProvider sp, CancellationToken ct);
    }

    private sealed class CommandWrapper<TCommand> : CommandWrapper where TCommand : ICommand
    {
        public override Task HandleAsync(ICommand command, IServiceProvider sp, CancellationToken ct) =>
            sp.GetRequiredService<ICommandHandler<TCommand>>().HandleAsync((TCommand)command, ct);
    }

    private abstract class ResultCommandWrapper<TResult>
    {
        public abstract Task<TResult> HandleAsync(ICommand<TResult> command, IServiceProvider sp, CancellationToken ct);
    }

    private sealed class ResultCommandWrapper<TCommand, TResult> : ResultCommandWrapper<TResult> where TCommand : ICommand<TResult>
    {
        public override Task<TResult> HandleAsync(ICommand<TResult> command, IServiceProvider sp, CancellationToken ct) =>
            sp.GetRequiredService<ICommandHandler<TCommand, TResult>>().HandleAsync((TCommand)command, ct);
    }
}

public static class CqrsRegistration
{
    /// <summary>Registers the dispatcher and every query/command handler found in <paramref name="assembly"/>.</summary>
    public static IServiceCollection AddCqrs(this IServiceCollection services, Assembly assembly)
    {
        services.AddScoped<IDispatcher, Dispatcher>();
        foreach (var type in assembly.GetTypes().Where(t => t is { IsAbstract: false, IsInterface: false }))
            foreach (var itf in type.GetInterfaces().Where(i => i.IsGenericType))
            {
                var def = itf.GetGenericTypeDefinition();
                if (def == typeof(IQueryHandler<,>) || def == typeof(ICommandHandler<>) || def == typeof(ICommandHandler<,>))
                    services.AddScoped(itf, type);
            }
        return services;
    }
}
