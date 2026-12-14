namespace AzertyCommander;

internal sealed record CommanderTheme(
    string Id, string Title, string Window, string Panel, string Input, string Text,
    string Folders, string Marked, string Selection, string SelectionText, string ActivePanel, string ActivePath)
{
    public static IReadOnlyList<CommanderTheme> Presets { get; } =
    [
        new("blue", "Синяя", "#C9DAEE", "#DFEBF8", "#F1F7FE", "#152D47",
            "#164A82", "#872217", "#A5CBF1", "#152D47", "#ADC9E6", "#D5E9FF"),
        new("coffee", "Кофе с молоком", "#DFCEBC", "#EEDFCC", "#FAF2E6", "#392A21",
            "#68402C", "#8A241D", "#E4BC99", "#392A21", "#CEAD90", "#F2D4B7"),
        new("dark", "Тёмная", "#202329", "#2B3038", "#191C22", "#EBEEF4",
            "#A9D0FF", "#FFC783", "#34567F", "#FFFFFF", "#3A4B61", "#293D53")
    ];

    public static CommanderTheme? Find(string? id) => Presets.FirstOrDefault(theme => theme.Id == id);

    public Color WindowColor => ColorTranslator.FromHtml(Window);
    public Color PanelColor => ColorTranslator.FromHtml(Panel);
    public Color InputColor => ColorTranslator.FromHtml(Input);
    public Color TextColor => ColorTranslator.FromHtml(Text);
    public Color HighlightColor => ColorTranslator.FromHtml(Selection);
    public Color HighlightTextColor => ColorTranslator.FromHtml(SelectionText);

    public AppThemeSettings ApplyTo(AppThemeSettings custom)
    {
        var settings = custom.Clone();
        settings.FileTextColor = Text;
        settings.FolderTextColor = Folders;
        settings.MarkedTextColor = Marked;
        settings.ListBackgroundColor = Input;
        settings.SelectedBackgroundColor = Selection;
        settings.SelectedTextColor = SelectionText;
        settings.ActivePanelBackgroundColor = ActivePanel;
        settings.ActivePathBackgroundColor = ActivePath;
        return settings;
    }

    public static void ApplyChrome(Control control, CommanderTheme? theme)
    {
        if (control is FilePanel) return;

        if (control is ToolStrip strip)
        {
            strip.BackColor = theme?.PanelColor ?? Color.Empty;
            strip.ForeColor = theme?.TextColor ?? Color.Empty;
            if (theme is null) strip.RenderMode = ToolStripRenderMode.System;
            else strip.Renderer = new PaletteRenderer(theme);
            foreach (ToolStripItem item in strip.Items)
                ConfigureItem(item, theme, strip.Renderer);
            return;
        }

        if (control is Form or TableLayoutPanel or SplitContainer or SplitterPanel or Label or TextBoxBase or Button)
        {
            control.ForeColor = theme?.TextColor ?? Color.Empty;
            control.BackColor = theme is null ? Color.Empty : control switch
            {
                TextBoxBase => theme.InputColor,
                Button => theme.PanelColor,
                Label => Color.Transparent,
                _ => theme.WindowColor
            };
        }

        if (control is Button button) ApplyButton(button, theme);
        foreach (Control child in control.Controls) ApplyChrome(child, theme);
    }

    public static void ApplyButton(Button button, CommanderTheme? theme)
    {
        button.FlatStyle = theme is null ? FlatStyle.System : FlatStyle.Flat;
        button.ForeColor = theme?.TextColor ?? Color.Empty;
        button.BackColor = theme?.PanelColor ?? Color.Empty;
        button.UseVisualStyleBackColor = theme is null;
        if (theme is not null)
        {
            button.FlatAppearance.BorderColor = theme.HighlightColor;
            button.FlatAppearance.MouseOverBackColor = theme.WindowColor;
            button.FlatAppearance.MouseDownBackColor = theme.InputColor;
        }
    }

    private static void ConfigureItem(ToolStripItem item, CommanderTheme? theme, ToolStripRenderer renderer)
    {
        item.ForeColor = theme?.TextColor ?? Color.Empty;
        if (item is ToolStripControlHost host)
        {
            host.Control.BackColor = theme?.InputColor ?? Color.Empty;
            host.Control.ForeColor = theme?.TextColor ?? Color.Empty;
        }
        if (item is not ToolStripDropDownItem { HasDropDownItems: true } parent) return;
        parent.DropDown.ForeColor = item.ForeColor;
        parent.DropDown.BackColor = theme?.PanelColor ?? Color.Empty;
        parent.DropDown.Renderer = renderer;
        foreach (ToolStripItem child in parent.DropDownItems) ConfigureItem(child, theme, renderer);
    }

    private sealed class PaletteRenderer(CommanderTheme theme) : ToolStripProfessionalRenderer(new PaletteColors(theme))
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.Item.Enabled)
                e.TextColor = e.Item.Selected || e.Item.Pressed ? theme.HighlightTextColor : theme.TextColor;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            if (e.Item is { Enabled: true } item)
                e.ArrowColor = item.Selected || item.Pressed ? theme.HighlightTextColor : theme.TextColor;
            base.OnRenderArrow(e);
        }
    }

    private sealed class PaletteColors(CommanderTheme theme) : ProfessionalColorTable
    {
        public override Color MenuStripGradientBegin => theme.PanelColor;
        public override Color MenuStripGradientEnd => theme.PanelColor;
        public override Color ToolStripGradientBegin => theme.PanelColor;
        public override Color ToolStripGradientMiddle => theme.PanelColor;
        public override Color ToolStripGradientEnd => theme.PanelColor;
        public override Color StatusStripGradientBegin => theme.PanelColor;
        public override Color StatusStripGradientEnd => theme.PanelColor;
        public override Color ToolStripDropDownBackground => theme.PanelColor;
        public override Color ImageMarginGradientBegin => theme.PanelColor;
        public override Color ImageMarginGradientMiddle => theme.PanelColor;
        public override Color ImageMarginGradientEnd => theme.PanelColor;
        public override Color MenuItemSelected => theme.HighlightColor;
        public override Color MenuItemSelectedGradientBegin => theme.HighlightColor;
        public override Color MenuItemSelectedGradientEnd => theme.HighlightColor;
        public override Color MenuItemPressedGradientBegin => theme.HighlightColor;
        public override Color MenuItemPressedGradientMiddle => theme.HighlightColor;
        public override Color MenuItemPressedGradientEnd => theme.HighlightColor;
        public override Color ButtonSelectedGradientBegin => theme.HighlightColor;
        public override Color ButtonSelectedGradientMiddle => theme.HighlightColor;
        public override Color ButtonSelectedGradientEnd => theme.HighlightColor;
        public override Color ButtonPressedGradientBegin => theme.HighlightColor;
        public override Color ButtonPressedGradientMiddle => theme.HighlightColor;
        public override Color ButtonPressedGradientEnd => theme.HighlightColor;
        public override Color MenuItemBorder => theme.HighlightColor;
        public override Color MenuBorder => theme.HighlightColor;
        public override Color ToolStripBorder => theme.WindowColor;
        public override Color SeparatorDark => theme.HighlightColor;
        public override Color SeparatorLight => theme.PanelColor;
    }
}
