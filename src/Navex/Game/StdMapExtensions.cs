using FFXIVClientStructs.Interop;
using FFXIVClientStructs.STD;

namespace Navex.Game;

public static unsafe class StdMapExtensions
{
    public static TV* FindPtr<TK, TV>
    (
        ref this StdMap<TK, Pointer<TV>> map,
        TK                               key
    ) where TK : unmanaged, IComparable where TV : unmanaged =>
        map.TryGetValuePointer(key, out var ptr) &&
        ptr != null ?
            ptr->Value :
            null;
}
