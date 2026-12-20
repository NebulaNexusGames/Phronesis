using System;

/// <summary>
/// Общий контракт для рычагов и кнопок, которые могут включать механизмы.
/// </summary>
public interface IPuzzleActivator
{
    bool IsActivated { get; }
    event Action<bool> StateChanged;
    void SetActivated(bool activated, bool needAnimation);
}
