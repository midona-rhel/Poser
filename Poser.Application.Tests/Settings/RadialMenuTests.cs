using Poser.Application.Input;
using Poser.Documents.Config;

namespace Poser.Application.Tests.Settings;

public sealed class RadialMenuTests
{
    [Fact]
    public void Only_saved_children_replace_the_action_and_clearing_a_parent_keeps_its_neighbours()
    {
        var draft = new RadialMenu(new UIConfiguration());
        draft.EditChildren(0);
        draft.Back();
        Assert.Equal("Translate mode", draft.Choose(0));
        Assert.Empty(draft.Submenus());
        draft.EditChildren(0);
        draft.Assign(1, "Rotate mode");
        draft.EditChildren(1);
        draft.Assign(7, "Undo");
        var saved = new UIConfiguration { RadialSubmenus = draft.Submenus() };
        draft.Assign(7, "Redo");

        var menu = new RadialMenu(saved);
        Assert.Null(menu.Choose(0));
        Assert.Equal("Translate mode", menu.Title);
        Assert.Null(menu.Choose(1));
        Assert.Equal("Undo", menu.Choose(7));
        menu.Back();
        Assert.Equal("Translate mode", menu.Title);
        menu.Back();
        Assert.Equal("Redo", menu.Choose(7));

        menu.EditChildren(1);
        menu.Assign(2, "Redo");
        menu.Back();
        menu.Assign(0, "");
        Assert.Null(menu.Choose(0));
        Assert.False(menu.HasChildren(0));
        Assert.True(menu.HasChildren(1));
    }

    [Fact]
    public void Older_short_menus_leave_missing_directions_empty()
    {
        var menu = new RadialMenu(new UIConfiguration { RadialActions = ["Undo"] });
        Assert.Equal("Undo", menu.Choose(0));
        Assert.Null(menu.Choose(7));
        Assert.Null(menu.Choose(-1));
    }
}
