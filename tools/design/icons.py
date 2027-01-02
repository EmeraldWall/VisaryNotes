"""Makes the app's icon font: the few Fluent System Icons the app uses, cut out of Microsoft's font.

Usage: python3 tools/design/icons.py <folder with FluentSystemIcons-Regular.ttf and .json>
Both files are in the fonts folder of github.com/microsoft/fluentui-system-icons (MIT, licenses/fluent-icons-MIT.txt).
Needs fontTools. Writes Resources/Fonts/FluentIcons.ttf and Controls/Icons.cs in the app.
"""
import json
import os
import sys

from fontTools import subset

APP = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'src', 'VisaryNotes.App')

ICONS = {
    'Alarm': 'clock_alarm', 'Archive': 'archive', 'Open': 'open', 'Storage': 'storage', 'AddFile': 'document_add', 'Back': 'arrow_left', 'Bold': 'text_bold', 'Bullets': 'text_bullet_list_ltr',
    'Camera': 'camera', 'Crop': 'crop', 'Draw': 'inking_tool', 'Pages': 'document_multiple', 'Pictures': 'image_multiple', 'Print': 'print', 'Scan': 'scan_camera',
    'Sign': 'signature', 'Text': 'text_t', 'Turn': 'arrow_rotate_clockwise', 'Move': 'document_arrow_right', 'Look': 'wand',
    'Calendar': 'calendar_ltr', 'BoxOff': 'checkbox_unchecked', 'BoxOn': 'checkbox_checked', 'Check': 'checkmark', 'Checklist': 'task_list_ltr', 'CleanUp': 'broom', 'Close': 'dismiss',
    'Code': 'code', 'Contents': 'text_bullet_list_tree', 'Copy': 'copy', 'Delete': 'delete', 'Density': 'text_line_spacing',
    'Down': 'chevron_down', 'Edit': 'edit', 'Folder': 'folder_open', 'Forward': 'chevron_right', 'GoToPage': 'document_page_number',
    'Hand': 'hand_right', 'Heading': 'text_header_2', 'Highlight': 'highlight', 'Import': 'arrow_import', 'Italic': 'text_italic',
    'Language': 'local_language', 'Licence': 'document_text', 'Link': 'link', 'Minus': 'subtract', 'More': 'more_horizontal',
    'MoreVertical': 'more_vertical', 'Notes': 'note', 'Pin': 'pin', 'Plus': 'add', 'Preview': 'book_open', 'Previous': 'chevron_left',
    'Quote': 'text_quote', 'Redo': 'arrow_redo', 'RemoveReminder': 'alert_off', 'Rename': 'rename', 'Restore': 'arrow_counterclockwise',
    'Save': 'save', 'Search': 'search', 'Select': 'multiselect_ltr', 'Send': 'send', 'Settings': 'settings', 'Share': 'share_android',
    'Shield': 'shield', 'TextSize': 'text_font_size', 'Theme': 'dark_theme', 'Underline': 'text_underline', 'Undo': 'arrow_undo', 'Unpin': 'pin_off', 'Up': 'chevron_up',
}

folder = sys.argv[1]
codes = json.load(open(os.path.join(folder, 'FluentSystemIcons-Regular.json')))
used = {name: codes[f'ic_fluent_{icon}_24_regular'] for name, icon in ICONS.items()}

options = subset.Options()
options.layout_features = []
options.hinting = False
font = subset.load_font(os.path.join(folder, 'FluentSystemIcons-Regular.ttf'), options)
cutter = subset.Subsetter(options)
cutter.populate(unicodes=used.values())
cutter.subset(font)
subset.save_font(font, os.path.join(APP, 'Resources', 'Fonts', 'FluentIcons.ttf'), options)

constants = '\n'.join(f'    public const string {name} = "\\U{code:08X}";' for name, code in used.items())
with open(os.path.join(APP, 'Controls', 'Icons.cs'), 'w') as f:
    f.write(f'''namespace VisaryNotes.App.Controls;

/// <summary>
/// Microsoft's Fluent System Icons, regular weight, as characters of the small font made by tools/design/icons.py.
/// Generated together with the font. Do not edit.
/// </summary>
public static class Icons
{{
{constants}

    public static Label Make(string icon, string color = "Ink")
    {{
        var label = new Label {{ Text = icon, Style = (Style)Application.Current!.Resources["Icon24"] }};
        label.SetDynamicResource(Label.TextColorProperty, color);
        return label;
    }}
}}
''')
print(len(used), 'icons')
