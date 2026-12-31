namespace Navex.Game.Scene.Links.Abstracts;

public abstract record TransferExecutionSpec
(
    TransferTransitionKind TransitionKind,
    LayoutTriggerVolume?   TriggerVolume = null
);
