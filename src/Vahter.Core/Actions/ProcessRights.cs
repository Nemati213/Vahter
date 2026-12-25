namespace Vahter.Core.Actions;

[Flags]
public enum ProcessRights
{
    None = 0,
    Terminate = 1,
    SuspendResume = 2,
    SetInformation = 4,
}
