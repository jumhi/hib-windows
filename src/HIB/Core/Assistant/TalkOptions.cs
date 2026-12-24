// H.I.B: what talking with the assistant needs from the system.
using System;
using HIB.Features.PhoneAgent;

namespace HIB.Core.Assistant;

public sealed class TalkOptions
{
    public Func<IMicrophone> Microphone { get; set; } = () => OperatingSystem.IsWindows() ? new Windows.WindowsMicrophone() : new NoMicrophone();
    /// <summary>Null: the AI of the user's own Gemini key.</summary>
    public IEars? Ears { get; set; }
    public Func<IMouth?> Mouth { get; set; } = () => OperatingSystem.IsWindows() ? new Windows.WindowsMouth() : null;

    sealed class NoMicrophone : IMicrophone
    {
        public bool IsThere => false;
        public IDisposable? Open(Action<short[]> took, Action ended) => null;
    }
}
