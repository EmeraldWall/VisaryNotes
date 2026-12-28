using System.Text.Json;
using Android.Content;
using Rect = Android.Graphics.Rect;
using Android.Views;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using VisaryNotes.App.Controls;
using VisaryNotes.Core.Data;
using AView = Android.Views.View;

namespace VisaryNotes.App.Platforms.Android.Handlers;

/// <summary>Adds a <see cref="SelectionWebView"/>'s actions to the system text selection toolbar.</summary>
public sealed class SelectionWebViewHandler : WebViewHandler
{
    /// <summary>The view fills its place. Without that Android tells the page that the screen has no height (100vh is 0).</summary>
    protected override global::Android.Webkit.WebView CreatePlatformView() => new SelectionPlatformWebView(this, Context)
    {
        LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
    };

    private sealed class SelectionPlatformWebView(WebViewHandler handler, Context context) : MauiWebView(handler, context)
    {
        private readonly WebViewHandler _handler = handler;

        public override ActionMode? StartActionMode(ActionMode.ICallback? callback, ActionModeType type) =>
            base.StartActionMode(Wrap(callback), type);

        public override ActionMode? StartActionMode(ActionMode.ICallback? callback) =>
            base.StartActionMode(Wrap(callback));

        private ActionMode.ICallback? Wrap(ActionMode.ICallback? callback) =>
            callback is null || _handler.VirtualView is not SelectionWebView { SelectionActions.Count: > 0 } view
                ? callback
                : new Callback(callback, view);
    }

    /// <summary>The page's own callback, with the app's actions placed first.</summary>
    private sealed class Callback(ActionMode.ICallback inner, SelectionWebView view) : ActionMode.Callback2
    {
        private const int Group = 0x5649; // "VI"
        private const int FirstId = 0x56490000;

        public override bool OnCreateActionMode(ActionMode? mode, IMenu? menu)
        {
            var created = inner.OnCreateActionMode(mode, menu);
            AddActions(menu);
            return created;
        }

        public override bool OnPrepareActionMode(ActionMode? mode, IMenu? menu)
        {
            var prepared = inner.OnPrepareActionMode(mode, menu);
            AddActions(menu);
            return prepared;
        }

        public override bool OnActionItemClicked(ActionMode? mode, IMenuItem? item)
        {
            if (item is null || item.GroupId != Group)
                return inner.OnActionItemClicked(mode, item);
            var action = view.SelectionActions[item.ItemId - FirstId];
            // The page is asked before the toolbar closes, because closing it clears the selection.
            _ = TakeAsync(action.Id);
            mode?.Finish();
            return true;
        }

        private async Task TakeAsync(string action)
        {
            if (await view.CallAsync("vnTakeSelection") is not { Length: > 0 } raw)
                return;
            using var json = JsonDocument.Parse(raw);
            var r = json.RootElement;
            view.Raise(action, new Passage(r.GetProperty("text").GetString()!, r.GetProperty("before").GetString()!, r.GetProperty("after").GetString()!, r.GetProperty("page").GetInt32()));
        }

        public override void OnDestroyActionMode(ActionMode? mode) => inner.OnDestroyActionMode(mode);

        public override void OnGetContentRect(ActionMode? mode, AView? target, Rect? outRect)
        {
            if (inner is ActionMode.Callback2 floating)
                floating.OnGetContentRect(mode, target, outRect);
            else
                base.OnGetContentRect(mode, target, outRect);
        }

        /// <summary>The app's actions come first, in the order given; the system's follow.</summary>
        private void AddActions(IMenu? menu)
        {
            if (menu is null || menu.FindItem(FirstId) is not null)
                return;
            for (var i = 0; i < view.SelectionActions.Count; i++)
                menu.Add(Group, FirstId + i, i, view.SelectionActions[i].Label)?.SetShowAsAction(ShowAsAction.Always);
        }
    }
}
