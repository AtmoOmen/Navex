using Navex.Game.Scene.Links.Abstracts;
using Navex.Game.Scene.Links.Enums;
using Navex.Game.Scene.Links.Models;

namespace Navex.Game.Scene.Links.Specs;

public sealed record EnterPointTransferSpec
(
    LayoutTriggerVolume    Trigger,
    TransferTransitionKind TransitionKind
) : TransferExecutionSpec(TransitionKind, Trigger);
