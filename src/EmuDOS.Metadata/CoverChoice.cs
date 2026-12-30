namespace EmuDOS.Metadata;

/// <summary>A cover the user can pick: where it comes from, the title it is listed under, and its image.</summary>
/// <param name="ThumbnailUrl">A smaller version of the image, or the image itself when there is none.</param>
public sealed record CoverChoice(string Source, string Title, string Url, string ThumbnailUrl);
