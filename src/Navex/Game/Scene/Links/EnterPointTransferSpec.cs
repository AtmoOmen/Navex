using Navex.Game.Scene.Links.Abstracts;

namespace Navex.Game.Scene.Links;

public sealed record EnterPointTransferSpec
(
    LayoutTriggerVolume    Trigger,
    TransferTransitionKind TransitionKind
) : TransferExecutionSpec(TransitionKind, Trigger);
