"""Read-only source checks; does not compile or launch the Windows application."""
from pathlib import Path
import re
import xml.etree.ElementTree as ET

root = Path(__file__).resolve().parents[1]
xaml = ET.parse(root / 'src/VnFinanceExtractor.Desktop/MainWindow.xaml').getroot()
code = (root / 'src/VnFinanceExtractor.Desktop/MainWindow.xaml.cs').read_text(encoding='utf-8-sig')
events = {'Click', 'Checked', 'Unchecked', 'SelectionChanged', 'TextChanged', 'KeyDown'}
names = []
wired = 0

def inspect(node, template=False):
    global wired
    template = template or node.tag.rsplit('}', 1)[-1] in {'ControlTemplate', 'DataTemplate'}
    name = node.get('{http://schemas.microsoft.com/winfx/2006/xaml}Name')
    if name and not template:
        names.append(name)
    for event, handler in node.attrib.items():
        if event in events:
            assert re.search(r'\b' + re.escape(handler) + r'\s*\(', code), (event, handler)
            wired += 1
    for child in node:
        inspect(child, template)

inspect(xaml)
assert len(names) == len(set(names)), 'Duplicate names outside template scopes'
for node in xaml.iter():
    if node.get('{http://schemas.microsoft.com/winfx/2006/xaml}Name') in {'BtnDownloadFull', 'RadioCustomFull'}:
        assert node.get('Visibility') == 'Collapsed'
        assert node.get('IsEnabled') == 'False'
assert 'BtnDownloadFull.IsEnabled = !busy' not in code
assert 'Content="Tất cả" Tag="all"' in (root / 'src/VnFinanceExtractor.Desktop/MainWindow.xaml').read_text()
print(f'PASS: {wired} event bindings; names outside templates unique; full-history controls hidden; all-rows option present.')
