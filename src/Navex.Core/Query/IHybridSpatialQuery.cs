using System.Numerics;
using Navex.Core.Data;

namespace Navex.Core.Query;

public interface IHybridSpatialQuery
{
    Vector3? ResolveMapPoint
    (
        NavData              data,
        MapPointQueryRequest request
    );
}
