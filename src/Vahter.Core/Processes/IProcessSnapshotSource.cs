namespace Vahter.Core.Processes;

/// <summary>Снимок всех процессов одним вызовом системы. Вызывать из одного потока.</summary>
public interface IProcessSnapshotSource
{
    ProcessSnapshot Capture();
}
