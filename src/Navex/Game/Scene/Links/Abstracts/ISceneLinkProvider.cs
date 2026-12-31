using Navex.Game.Scene.Links.Models;

namespace Navex.Game.Scene.Links.Abstracts;

public interface ISceneLinkProvider
{
    void Collect
    (
        SceneLinkCollectContext   context,
        List<SceneLinkDescriptor> output
    );
}
