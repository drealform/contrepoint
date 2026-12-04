using System;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Abstractions;

public interface IUiDispatcher
{
    void Invoke(Action action);
    T Invoke<T>(Func<T> callback);
    Task InvokeAsync(Action action);
    Task<T> InvokeAsync<T>(Func<T> callback);
}
