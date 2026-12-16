using Navex.Core.Data;
using Navex.Core.Plan;

namespace Navex.Core.Query;

public interface IHybridPlanner
{
    NavigationPath Plan
    (
        NavData            data,
        HybridQueryRequest request,
        CancellationToken  cancel = default
    );
}
