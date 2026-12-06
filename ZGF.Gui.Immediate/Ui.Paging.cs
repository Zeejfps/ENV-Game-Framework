using ZGF.Desktop;

namespace ZGF.Gui.Immediate;

public abstract partial class Ui
{
    /// <summary>How much of what a scroll showed still shows after a trigger pages it, so the eye keeps its place.</summary>
    public const float TriggerPageOverlap = 48f;

    /// <summary>How a trigger's page glides: quickly, slowing into place, never past it.</summary>
    private static readonly Tween TriggerPageTween = Tween.OutCubic(0.3f);

    /// <summary>How many frames, once a page lands, the scroll brings focus into view itself, which it does by not moving:
    /// the frame focus is sent and the frame it moves.</summary>
    private const int TriggerPageLandingFrames = 2;

    /// <summary>A scroll gliding to where a trigger paged it, and the frames after it lands, while focus comes onto what
    /// shows without the scroll moving to show it.</summary>
    internal sealed class TriggerPage
    {
        public bool Moving;
        public float From;
        public float To;
        public float At;
        public double StartTime;
        public int Landing;
    }

    /// <summary>
    /// LT and RT page <paramref name="scrollId"/> up or down by what it shows less <see cref="TriggerPageOverlap"/>, while
    /// it is in the top layer and no text field takes keys, each hinted (<paramref name="upLabel"/>,
    /// <paramref name="downLabel"/>) while the scroll can still go that way. The scroll glides there, a press while it
    /// glides going on from where it was going, and a scroll moved by anything else meanwhile (a stick, a wheel) stops the
    /// glide where it is. Once it lands, focus goes to the first stop of <paramref name="group"/> shown whole, and the scroll
    /// stays where it glided to rather than moving again to show that stop, so the page never jumps back.
    /// Call it every frame the scroll is recorded. Whether a press started or redirected a glide this frame.
    /// </summary>
    public bool PageByTriggers(int scrollId, int group, string upLabel, string downLabel)
    {
        var scroll = GetState<ScrollState>(scrollId);
        var page = scroll.Page;
        GlidePage(scrollId, group, page);
        if (WantsTextInput || !InTopLayer)
            return false;

        var offset = ScrollOffset(scrollId).Y;
        var max = MathF.Max(0f, ScrollMax(scrollId).Y);
        var from = page.Moving ? page.To : offset;
        if (from > 0f)
            Hint(GamepadButton.LeftTrigger, upLabel);
        if (from < max)
            Hint(GamepadButton.RightTrigger, downLabel);

        var up = Input.IsGamepadPressed(GamepadButton.LeftTrigger);
        var down = Input.IsGamepadPressed(GamepadButton.RightTrigger);
        if (!up && !down)
            return false;
        var to = from;
        if (up != down && TryGetRect(scrollId, out var view))
        {
            var by = MathF.Max(view.Height / 2f, view.Height - TriggerPageOverlap);
            to = Math.Clamp(from + (down ? by : -by), 0f, max);
        }
        // A pull that pages nowhere, at an end or both at once, is kept from what reads after but not used.
        if (to == from)
        {
            Input.RefuseGamepad(GamepadButton.LeftTrigger);
            Input.RefuseGamepad(GamepadButton.RightTrigger);
            return false;
        }
        Input.TakeGamepad(GamepadButton.LeftTrigger);
        Input.TakeGamepad(GamepadButton.RightTrigger);

        (page.Moving, page.From, page.To, page.At, page.StartTime) = (true, offset, to, offset, Time);
        RequestUpdate();
        return true;
    }

    /// <summary>Moves <paramref name="page"/> on a frame, stopping it where the scroll is no longer where it left it, and
    /// sending focus into <paramref name="group"/> as it lands.</summary>
    private void GlidePage(int scrollId, int group, TriggerPage page)
    {
        if (page.Landing > 0)
        {
            page.Landing--;
            ScrollsToFocusItself(scrollId);
        }

        if (!page.Moving)
            return;

        var x = ScrollOffset(scrollId).X;
        var y = ScrollOffset(scrollId).Y;
        var progress = (float)((Time - page.StartTime) / TriggerPageTween.Duration);
        if (MathF.Abs(y - page.At) > 0.5f)
            progress = 1f;
        else if (progress < 1f)
        {
            page.At = page.From + (page.To - page.From) * TriggerPageTween.Evaluate(progress);
            ScrollTo(scrollId, x, page.At);
            ScrollsToFocusItself(scrollId);
            RequestUpdate();
            return;
        }

        page.Moving = false;
        if (MathF.Abs(y - page.At) <= 0.5f)
            ScrollTo(scrollId, x, page.To);
        FocusInto(group, remembered: false);
        ScrollsToFocusItself(scrollId);
        page.Landing = TriggerPageLandingFrames;
    }
}
