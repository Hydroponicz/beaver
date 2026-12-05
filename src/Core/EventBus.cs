using System;
using System.Collections.Generic;

namespace Beaver.Core;

/// <summary>
/// Simple typed publish/subscribe bus for presentation-level events.
/// Handlers subscribed to a base type (e.g. SimEvent) also receive derived events.
/// Single-threaded by design (main thread only).
/// </summary>
public sealed class EventBus
{
    private readonly struct Handler
    {
        public readonly Delegate Original;
        public readonly Action<object> Invoke;
        public Handler(Delegate original, Action<object> invoke) { Original = original; Invoke = invoke; }
    }

    private readonly Dictionary<Type, List<Handler>> _handlers = new();

    public void Subscribe<T>(Action<T> handler)
    {
        if (!_handlers.TryGetValue(typeof(T), out var list))
            _handlers[typeof(T)] = list = new List<Handler>();
        list.Add(new Handler(handler, o => handler((T)o)));
    }

    public void Unsubscribe<T>(Action<T> handler)
    {
        if (!_handlers.TryGetValue(typeof(T), out var list)) return;
        for (int i = list.Count - 1; i >= 0; i--)
            if (list[i].Original.Equals(handler)) { list.RemoveAt(i); return; }
    }

    /// <summary>Dispatches to handlers of the event's runtime type and all its base types.</summary>
    public void Publish(object evt)
    {
        for (var type = evt.GetType(); type != null && type != typeof(object); type = type.BaseType)
            Dispatch(type, evt);
        foreach (var iface in evt.GetType().GetInterfaces())
            Dispatch(iface, evt);
    }

    private void Dispatch(Type type, object evt)
    {
        if (!_handlers.TryGetValue(type, out var list)) return;
        // Iterate backwards so handlers may unsubscribe themselves during dispatch.
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (i >= list.Count) continue;
            try { list[i].Invoke(evt); }
            catch (Exception e) { Log.Error($"EventBus handler for {type.Name} threw: {e}"); }
        }
    }

    public void Clear() => _handlers.Clear();
}
