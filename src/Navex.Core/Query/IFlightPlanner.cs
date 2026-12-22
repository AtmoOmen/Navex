using Navex.Core.Data;
using Navex.Core.Plan;

namespace Navex.Core.Query;

public interface IFlightPlanner
{
    NavigationPath Plan
    (
        FlightNavData      data,
        LogicalLinkSet     links,
        FlightQueryRequest request,
        CancellationToken  cancel = default
    );
}
