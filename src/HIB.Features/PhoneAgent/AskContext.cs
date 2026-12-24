// H.I.B (docs/SPACE.md §24.3): what the assistant is told around a request: where its person is (what was asked before is in Talks).
using System;
using System.Collections.Generic;
using System.Linq;

namespace HIB.Features.PhoneAgent;

public static class AskPlace
{
    public static string Words(bool onPhone) => !onPhone ? "The user is at their PC."
        : "The user asked this on their phone and is looking at the phone, not at this PC. The phone shows your steps and your answer; H.I.B's own window is open on it right now, so go to the home screen or open the app you need first. \"Here\" and \"this\" without a device mean the phone. Put the whole answer in done: they can't see this PC's screen. Use show_on_screen only when they named a computer; otherwise say in words where it is.";
    public const string Answering = "A question that needs no device (a fact, advice, a text to write, a translation) is answered at once: call done with the full answer, without opening anything.";
}
