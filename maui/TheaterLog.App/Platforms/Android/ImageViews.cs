using Microsoft.Maui.Handlers;

namespace TheaterLog.App.Services;

/// <summary>Draws images with the plain image handler rather than Material 3's ShapeableImageView.</summary>
public static class ImageViews
{
    public static MauiAppBuilder UsePlainImageViews(this MauiAppBuilder builder) =>
        // ShapeableImageView forces its own hardware layer. Nested in Border's hardware layer, a poster loaded
        // straight from Glide's disk cache sometimes kept showing the placeholder until the list scrolled.
        // Artwork already clips through its Border, so the shapeable view adds nothing here.
        builder.ConfigureMauiHandlers(handlers => handlers.AddHandler<Image, ImageHandler>());
}
