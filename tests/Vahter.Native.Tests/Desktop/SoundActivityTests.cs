using Vahter.Native.Desktop;

namespace Vahter.Native.Tests.Desktop;

public sealed class SoundActivityTests
{
    [Fact]
    public void Silent_process_is_not_in_the_list_and_the_question_does_not_fail()
    {
        // У кого идёт звук, зависит от человека за компьютером, а без звуковой карты ответа может не быть
        for (var i = 0; i < 3; i++)
            Assert.DoesNotContain(Environment.ProcessId, new SoundActivity().GetProcessIds() ?? new HashSet<int>());
    }
}
