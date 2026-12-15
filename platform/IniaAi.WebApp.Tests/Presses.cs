using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;

namespace IniaAi.WebApp.Tests;

public static class Presses
{
    /// <summary>
    /// Finds a control and presses it in one step on the renderer's thread. A control found first and
    /// pressed later can carry an event handler that a render in between has replaced, and the press then
    /// fails with UnknownEventHandlerIdException, often only on a loaded CI machine; a MudMenu, for one,
    /// renders its button again after it first draws and again when it opens.
    /// </summary>
    public static Task PressAsync<TComponent>(this IRenderedComponent<TComponent> rendered, Func<IElement> find)
        where TComponent : IComponent
    {
        return rendered.InvokeAsync(() => find().Click());
    }
}
