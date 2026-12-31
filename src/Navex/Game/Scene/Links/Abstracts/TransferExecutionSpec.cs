using Navex.Game.Scene.Links.Enums;
using Navex.Game.Scene.Links.Models;

namespace Navex.Game.Scene.Links.Abstracts;

public abstract record TransferExecutionSpec
(
    TransferTransitionKind TransitionKind,
    LayoutTriggerVolume?   TriggerVolume = null
);
