using Navex.Core.Data;
using Navex.Core.Plan;

namespace Navex.Core.Query;

public interface IFlightPlanner
{
    NavigationPath Plan
    (
        FlightNavData      data,
        FlightQueryRequest request,
        CancellationToken  cancel = default
    );
}
