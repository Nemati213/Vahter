using Vahter.Core.Processes;

namespace Vahter.Core.Tree;

public interface IProcessTreeBuilder
{
    /// <summary>
    /// Строит дерево из свежего снимка. Скорости считает относительно предыдущего;
    /// без него или при нулевом промежутке скорости неизвестны.
    /// </summary>
    ProcessTree Build(ProcessSnapshot? previous, ProcessSnapshot current);
}
