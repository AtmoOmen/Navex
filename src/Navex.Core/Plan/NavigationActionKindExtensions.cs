namespace Navex.Core.Plan;

public static class NavigationActionKindExtensions
{
    extension
    (
        NavigationActionKind action
    )
    {
        public bool IsTransfer =>
            action is NavigationActionKind.Teleport or NavigationActionKind.ClientPath or NavigationActionKind.GimmickJump;

        public bool RequiresPreciseGroundArrival =>
            action is NavigationActionKind.Teleport or NavigationActionKind.ClientPath or NavigationActionKind.GimmickJump or NavigationActionKind.Jump;
    }
}
