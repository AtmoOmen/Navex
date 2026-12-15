namespace Navex.Core.Utils;

public readonly record struct OnDispose
(
    Action A
) : IDisposable
{
    public void Dispose() => A();
}
