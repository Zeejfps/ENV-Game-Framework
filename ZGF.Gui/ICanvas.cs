using ZGF.Geometry;

namespace ZGF.Gui;

/// <summary>A clip's rounded rect, in canvas coordinates: what is drawn is also cut to <see cref="Rect"/> with its
/// corners rounded by <see cref="Radius"/>.</summary>
public readonly record struct RoundedClip(RectF Rect, float Radius);

public interface ICanvas
{
    void DrawRect(in DrawRectInputs inputs);
    void DrawText(in DrawTextInputs inputs);

    /// <summary>
    /// Draws consecutive monospaced cells at a fixed pitch, one code point per cell.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The cell-grid counterpart to <see cref="DrawText"/>. Each code point goes straight to a
    /// glyph and onto its own column, with no shaping, no ligatures and no kerning — which is what
    /// makes it right for a terminal, where the grid decides the columns and the font does not get
    /// a say, and wrong for prose, where a glyph's form and advance depend on its neighbours.
    /// </para>
    /// <para>
    /// A cell two columns wide (CJK, most emoji) is drawn by putting its code point on the leading
    /// column and a space on the trailing one, so the glyph overhangs into the column the grid has
    /// already reserved for it. A cell holding a whole grapheme cluster rather than a single code
    /// point cannot be expressed here and belongs in <see cref="DrawText"/>.
    /// </para>
    /// </remarks>
    void DrawGlyphRun(in DrawGlyphRunInputs inputs);
    /// <summary>Draws the image <see cref="DrawImageInputs.ImageId"/> names, aspect-fit and centred in its rect;
    /// nothing when the canvas has no image by that id.</summary>
    void DrawImage(in DrawImageInputs inputs);
    void DrawBoxShadow(in DrawBoxShadowInputs inputs);
    void DrawLine(in DrawLineInputs inputs);
    void DrawCircle(in DrawCircleInputs inputs);
    void DrawBezier(in DrawBezierInputs inputs);
    void DrawCubicBezier(in DrawCubicBezierInputs inputs);

    bool TryGetClip(out RectF rect);
    void PushClip(RectF rect);

    /// <summary>Clips to <paramref name="rect"/> as <see cref="PushClip(RectF)"/> does, and also to it with its
    /// corners rounded by <paramref name="radius"/>, smoothly over the device pixel the curve crosses, until
    /// popped. A rounded clip inside another takes its place; a plain one inside keeps it. A canvas that cannot
    /// round clips clips to the rect.</summary>
    void PushClip(RectF rect, float radius) => PushClip(rect);

    /// <summary>The rounded rect the current clip also cuts to, as drawn; false while it is not rounded.</summary>
    bool TryGetRoundedClip(out RoundedClip clip)
    {
        clip = default;
        return false;
    }

    void PopClip();

    /// <summary>Multiplies a render-only opacity onto everything drawn until the matching
    /// <see cref="PopOpacity"/>; composes (nests) with any opacity already on the stack.</summary>
    void PushOpacity(float opacity);
    void PopOpacity();

    /// <summary>Offsets everything drawn (and nested clips) by (dx, dy) logical points until the
    /// matching <see cref="PopTranslation"/>; composes (nests) with any active transform. Affects
    /// drawing only — never layout.</summary>
    /// <remarks>What is drawn under a transform is snapped to the pixel grid where it sits without it,
    /// then moved and scaled exactly, so it keeps its shape and moves by fractions of a pixel rather than
    /// a pixel at a time; at identity it draws exactly as with none. Hence a subtree held still at a
    /// fractional offset is drawn soft, as a CSS transform is. Edges a transform leaves between pixels are
    /// faded by how much they cover them, which has limits: a clip's own edge still cuts at pixel centers,
    /// two transformed rects that abut can show a faint seam where both fade, and the Metal backend draws
    /// such edges hard until its shaders gain the fade.</remarks>
    void PushTranslation(float dx, float dy);
    void PopTranslation();

    /// <summary>Scales everything drawn (and nested clips) by (sx, sy) about the pivot point
    /// (pivotX, pivotY) — given in the current local coordinate space — until the matching
    /// <see cref="PopScale"/>; composes (nests) with any active transform. Affects drawing only —
    /// never layout. Pass a view's center as the pivot for a pop/zoom animation.</summary>
    /// <remarks>Snapped first and scaled after, as <see cref="PushTranslation"/> says. Text is drawn from
    /// glyphs rasterized at the scaled size, so it stays sharp; a cell grid's glyph runs are stretched.</remarks>
    void PushScale(float sx, float sy, float pivotX, float pivotY);
    void PopScale();

    float MeasureTextWidth(ReadOnlySpan<char> text, TextStyle style);

    /// <summary>
    /// Visual width (logical points) of the first <paramref name="prefixLength"/> UTF-16 units of a
    /// single line of <paramref name="text"/>, shaped <b>in context of the whole line</b> — the
    /// in-context analogue of <c>MeasureTextWidth(text[..prefixLength])</c>. Use it for caret/selection
    /// positioning: in cursive scripts (Arabic) a letter's advance depends on its neighbors, and a
    /// combining mark has zero advance, so re-measuring a detached prefix gives a wrong x. Computed by
    /// summing the advances of the shaped glyphs whose logical cluster precedes the caret, so it is
    /// exact for a unidirectional line (approximate across a bidi boundary).
    /// </summary>
    float MeasureTextPrefix(ReadOnlySpan<char> text, int prefixLength, TextStyle style);

    /// <summary>
    /// <see cref="MeasureTextPrefix"/> of every prefix of <paramref name="text"/> at once:
    /// <paramref name="offsets"/>, which has <c>text.Length + 1</c> slots, gets the width of the first
    /// k UTF-16 units at k, where a caret before unit k goes. This default measures each prefix in
    /// turn, which is fine for a canvas that measures without shaping; one that shapes text answers in
    /// one pass over the line.
    /// </summary>
    void MeasureTextPrefixes(ReadOnlySpan<char> text, TextStyle style, Span<float> offsets)
    {
        if (offsets.Length != text.Length + 1)
            throw new ArgumentException($"Needs {text.Length + 1} offsets for {text.Length} characters, not {offsets.Length}.", nameof(offsets));
        for (var k = 0; k < offsets.Length; k++)
            offsets[k] = MeasureTextPrefix(text, k, style);
    }

    float MeasureTextLineHeight(TextStyle style);

    /// <summary>
    /// The box one cell occupies for <paramref name="style"/>, and the pitch
    /// <see cref="DrawGlyphRun"/> will place columns at. See <see cref="CellMetrics"/>.
    /// </summary>
    CellMetrics MeasureCellSize(TextStyle style);

    int GetImageWidth(string imageId);
    int GetImageHeight(string imageId);

    /// <summary>Device pixels per logical point (1 on non-HiDPI surfaces).</summary>
    float DpiScale => 1f;

    /// <summary>
    /// Creates the image under <paramref name="imageId"/>, or replaces its pixels
    /// (and size) if it already exists. Pixel data is straight-alpha RGBA8 in
    /// top-down row order. Returns false on canvases without image support.
    /// </summary>
    bool CreateOrUpdateRgbaImage(string imageId, int widthPx, int heightPx, ReadOnlySpan<byte> rgbaTopDown) => false;

    /// <summary>Whether <see cref="CreateOrUpdateSharedTextureImage"/> can import textures of
    /// <paramref name="kind"/> on this canvas.</summary>
    bool SupportsSharedTextures(SharedTextureKind kind) => false;

    /// <summary>The GPU this canvas draws on, on Windows, when its backend can tell; null otherwise. Whatever hands it
    /// shared textures must make them on this adapter, as one made on another cannot be opened.</summary>
    GpuAdapterLuid? GpuAdapter => null;

    /// <summary>
    /// Creates the image under <paramref name="imageId"/>, or replaces its contents (and size) if it
    /// already exists, by copying <paramref name="texture"/> on the GPU. The texture is only read during
    /// the call. Returns false when the canvas cannot import it.
    /// </summary>
    bool CreateOrUpdateSharedTextureImage(string imageId, in SharedTexture texture) => false;

    bool HasImage(string imageId) => false;

    /// <summary>Removes the image at once: later draws of the id draw nothing and the id can be given again. A draw of
    /// it staged before still draws what it had.</summary>
    void RemoveImage(string imageId) { }
}