using Android.Content.Res;
using Android.Widget;
using Microsoft.Maui.Handlers;

namespace TheaterLog.App.Services;

/// <summary>Keeps text inputs borderless so <see cref="Design.Field"/> and the search pill draw the Material 3 frame.</summary>
public static class TextInputs
{
    public static MauiAppBuilder UseBorderlessTextInputs(this MauiAppBuilder builder)
    {
        // Material 3 mode wraps Entry and Editor in outlined TextInputLayouts, which would double up with Field's frame.
        builder.ConfigureMauiHandlers(handlers =>
        {
            handlers.AddHandler<Entry, EntryHandler>();
            handlers.AddHandler<Editor, EditorHandler>();
        });

        // DatePicker keeps its Material 3 handler for the calendar dialog; only the native underline is hidden.
        ViewHandler.ViewMapper.AppendToMapping("BorderlessTextInput", (handler, view) =>
        {
            if (view is IEntry or IEditor or IDatePicker && handler.PlatformView is EditText edit)
                edit.BackgroundTintList = ColorStateList.ValueOf(global::Android.Graphics.Color.Transparent);
        });
        return builder;
    }
}
