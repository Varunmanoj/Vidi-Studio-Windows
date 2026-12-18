from pathlib import Path
import unittest
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
XAML = ROOT / 'Vidi Studio Windows' / 'MainWindow.xaml'
XAML_NS = '{http://schemas.microsoft.com/winfx/2006/xaml}Name'


class InspectorFooter(unittest.TestCase):
    def setUp(self):
        self.tree = ET.parse(XAML)
        self.names = {element.get(XAML_NS): element for element in self.tree.iter() if element.get(XAML_NS)}

    def test_settings_gear_is_in_the_inspector_footer(self):
        gear = self.names['InspectorSettingsButton']
        self.assertEqual(gear.get('Content'), '\uE713')
        self.assertEqual(gear.get('Click'), 'Settings_Click')
        self.assertEqual(gear.get('AutomationProperties.Name'), 'Settings')
        self.assertEqual(gear.get('Grid.Column'), '3')

    def test_header_exposes_the_inspector_toggle_without_a_duplicate_folder_action(self):
        self.assertNotIn('TopOpenFolderButton', self.names)
        toggle = self.names['TopInspectorToggle']
        self.assertEqual(toggle.get('Tag'), 'show-inspector')
        self.assertTrue(toggle.tag.endswith('}ToggleButton'))
        self.assertEqual(toggle.get('Checked'), 'PanelVisibilityToggle_Changed')
        self.assertEqual(toggle.get('Unchecked'), 'PanelVisibilityToggle_Changed')
        actions_source = XAML.with_name('MainWindow.Commands.cs').read_text(encoding='utf-8')
        handler = actions_source.split('void PanelVisibilityToggle_Changed(', 1)[1].split('\n    }', 1)[0]
        self.assertIn('button.IsChecked == true', handler)
        self.assertIn('RunDesktopCommandAsync(projects ? "show-projects" : "show-inspector")', handler)
        self.assertIn('finally { SyncPanelVisibilityToggles(); }', handler)
        self.assertEqual(toggle.get('AutomationProperties.AutomationId'), 'show-inspector')
        actions = next(parent for parent in self.tree.iter() if toggle in list(parent))
        self.assertEqual(actions.get('Grid.Column'), '1')
        self.assertEqual(actions.get('HorizontalAlignment'), 'Right')

    def test_inspector_footer_keeps_folder_and_configuration_actions(self):
        clicks = {element.get('Click') for element in self.tree.iter()}
        self.assertIn('Reveal_Click', clicks)
        self.assertIn('OpenConfiguration_Click', clicks)


if __name__ == '__main__':
    unittest.main()
