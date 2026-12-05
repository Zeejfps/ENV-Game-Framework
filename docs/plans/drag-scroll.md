# Drag to scroll, with momentum

A touchscreen (a Steam Deck's) reaches GLFW as the mouse: a touch is a left press, a finger moving is the pointer
moving with the button down, a lift is the release. Nothing tells a touch from a mouse. So today a finger can press
anything, but a page only scrolls by its bar's thumb, a target far too small for a finger, and never by the page.

## What changes

`Ui.PointerDragScrolls`, a property the app sets each frame (off by default, so the desktop's mouse is untouched; the
app turns it on in its couch layout, where a pointer is most likely a finger):

- A left press anywhere in a scroll, on its background or on anything in it, starts nothing new: the press goes to
  what is under it as it does today.
- Once the pointer has moved `DragScrollSlop` (10 points) from where it went down with the button held, the drag is a
  scroll: the innermost scroll under the press that can move along the drag's main axis takes it (a sideways drag over
  a shelf moves the shelf, an upward one the page under it, as the wheel's gesture picks one), and from then the
  content follows the pointer one to one, from where it stood when the drag took it, so nothing jumps by the slop.
- The press loses what it pressed: whatever held the pointer (`_active`) lets go of it without a click, and nothing is
  hovered while the drag lasts, so the button the finger started on neither clicks on the lift nor stays lit.
- On release the content keeps going at the speed the pointer had over its last ~100 ms, slowing as a phone's does
  (velocity decaying by `exp(-t / 0.325 s)`), until it is slower than 10 points a second or reaches an end, where it
  stops (no rubber band). A wheel turn, a new press, `ScrollTo`, a glide or anything else moving the offset stops it,
  as `ScrollGlide.StopIfMoved` stops a glide.
- What drags for itself keeps the pointer: a slider, a range slider, a split pane's divider, a number field's scrub, a
  dock space's handles, a table's column border, a web view and a scroll's own thumbs call `Ui.KeepPointerDrag(id)`
  while held, and a drag that starts on one of them never becomes a scroll. Text fields and selectable text do not:
  with drag scrolling on, a drag over text scrolls rather than selects, as on a phone.

## Where

- `Ui.Layout.cs`: the drag's state (press point, the scroll taken, the offset it started from, recent samples for the
  speed) beside the wheel's; resolved in `BeginScrolls` from the input as the wheel is, applied in `Scroll(id)` where
  the wheel's delta is; the fling a `ScrollFling` per axis in `ScrollState`, stepped there as `ScrollGlide` is.
- `Ui.cs`: `Interact` and `IsHovered` see the drag's sentinel as the active element, so nothing is hovered or clicked
  while it lasts; `_activeSeen` is kept for it.
- Widgets listed above call `KeepPointerDrag`.
- `ImmediateGuiAppHost`: frames keep coming while a fling moves (`RequestUpdate`, as a glide does).

## Tests (`ZGF.Gui.Immediate.Tests`, through `UiFrames`)

- Off by default: a drag over a scroll's content moves nothing, and a press and release on a button clicks it.
- A drag past the slop moves the content one to one, a drag inside it moves nothing and a release there clicks.
- A drag that starts on a button scrolls and does not click it, and nothing is hovered meanwhile.
- A sideways drag over a horizontal scroll inside a vertical one moves the inner; an upward one the outer.
- A fast release flings on and slows to a stop, never past the end; a slow one stops where it is.
- A new press during a fling stops it where it is.
- A drag starting on a slider moves the slider, not the page.

## App

`RunWorldApp` sets `ui.PointerDragScrolls = preferences.Layout == LayoutMode.Couch` each frame, beside
`FocusScrollMargin`; the couch docs say a finger drags any page, list or shelf.
