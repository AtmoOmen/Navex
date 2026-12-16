using Navex.Core.Data;
using Navex.Core.Plan;

namespace Navex.Core.Query;

public interface IGroundPlanner
{
    NavigationPath Plan
    (
        GroundNavData      data,
        LogicalLinkSet     links,
        GroundQueryRequest request,
        CancellationToken  cancel = default
    );
}
