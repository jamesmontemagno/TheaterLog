using Android.Views;
using Android.Widget;
using Android.Content.Res;
using Google.Android.Material.Button;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using TheaterLog.App.Design;

namespace TheaterLog.App.Services;

public sealed class CircleSectionsHandler : ViewHandler<CircleSections, MaterialButtonToggleGroup>
{
    private readonly int watchedId = Android.Views.View.GenerateViewId();
    private readonly int wishlistId = Android.Views.View.GenerateViewId();
    public static readonly IPropertyMapper<CircleSections, CircleSectionsHandler> Mapper =
        new PropertyMapper<CircleSections, CircleSectionsHandler>(ViewMapper)
        {
            [nameof(CircleSections.SelectedIndex)] = (handler, _) => handler.UpdateSelection()
        };

    public CircleSectionsHandler() : base(Mapper) { }

    protected override MaterialButtonToggleGroup CreatePlatformView()
    {
        var group = new MaterialButtonToggleGroup(Context) { SingleSelection = true, SelectionRequired = true };
        group.AddView(Button("Watched", watchedId));
        group.AddView(Button("Wishlist", wishlistId));
        return group;
    }

    private MaterialButton Button(string text, int id)
    {
        var button = new MaterialButton(Context)
        {
            Id = id, Text = text,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1)
        };
        button.SetAllCaps(false);
        var density = Context.Resources!.DisplayMetrics!.Density;
        button.SetMinHeight((int)(48 * density));
        button.SetPadding((int)(12 * density), (int)(8 * density), (int)(12 * density), (int)(8 * density));
        int[][] states = [[Android.Resource.Attribute.StateChecked], []];
        button.BackgroundTintList = new ColorStateList(states, [Palette.GoldContainer.ToPlatform(), Android.Graphics.Color.Transparent]);
        button.SetTextColor(new ColorStateList(states, [Palette.OnGoldContainer.ToPlatform(), Palette.OnSurface.ToPlatform()]));
        button.StrokeColor = ColorStateList.ValueOf(Palette.Outline.ToPlatform());
        button.StrokeWidth = Math.Max(1, (int)density);
        button.CornerRadius = (int)(Themes.Radius(24) * density);
        return button;
    }

    protected override void ConnectHandler(MaterialButtonToggleGroup platformView)
    {
        base.ConnectHandler(platformView);
        platformView.ButtonChecked += Checked;
        UpdateSelection();
    }

    protected override void DisconnectHandler(MaterialButtonToggleGroup platformView)
    {
        platformView.ButtonChecked -= Checked;
        base.DisconnectHandler(platformView);
    }

    private void Checked(object? sender, MaterialButtonToggleGroup.ButtonCheckedEventArgs args)
    {
        var id = PlatformView.CheckedButtonId;
        if (id == watchedId || id == wishlistId) VirtualView.SelectedIndex = id == watchedId ? 0 : 1;
    }

    private void UpdateSelection()
    {
        PlatformView.Check(VirtualView.SelectedIndex == 0 ? watchedId : wishlistId);
        PlatformView.FindViewById(watchedId)!.ContentDescription = VirtualView.SelectedIndex == 0 ? "Watched, selected" : "Watched";
        PlatformView.FindViewById(wishlistId)!.ContentDescription = VirtualView.SelectedIndex == 1 ? "Wishlist, selected" : "Wishlist";
    }
}
