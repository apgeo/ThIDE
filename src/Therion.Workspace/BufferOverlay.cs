using Therion.Syntax;

namespace Therion.Workspace;

/// <summary>
/// An unsaved editor buffer to overlay on its file (see <see cref="TherionWorkspace.OverlayBuffers"/>).
/// </summary>
/// <param name="Path">The file the buffer edits.</param>
/// <param name="Text">The buffer's text.</param>
/// <param name="Parse">
/// The editor's own parse of exactly <paramref name="Text"/> as <paramref name="Path"/>, when it has one:
/// the workspace then takes it as is, instead of parsing the text again, and a bind already made of it
/// is reused too. Null: the workspace parses <paramref name="Text"/> itself.
/// </param>
/// <param name="ParsedWith">
/// The options <paramref name="Parse"/> was made with (null = <see cref="ParserOptions.Default"/>). A parse
/// made with other options than the workspace's (strict mode toggled since) is not used.
/// </param>
public sealed record BufferOverlay(
    string Path,
    string Text,
    ParseResult<TherionFile>? Parse = null,
    ParserOptions? ParsedWith = null);
