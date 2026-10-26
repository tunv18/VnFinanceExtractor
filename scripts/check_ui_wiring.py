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

client = (root / 'src/VnFinanceExtractor.Infrastructure/Services/AssistantChatClient.cs').read_text()
window = (root / 'src/VnFinanceExtractor.Desktop/FinancialChatWindow.cs').read_text()
assert 'Ollama' not in client + window
assert 'kilo-auto/free' in client
assert 'open_financial_data_editor' in client
assert 'ProtectedData.Protect' in (root / 'src/VnFinanceExtractor.Desktop/AssistantCredentialStore.cs').read_text()
auto = (root / 'src/VnFinanceExtractor.Infrastructure/Services/AutomaticReportService.cs').read_text()
assert 'DigitalizeFileAsync(' not in auto and 'ProcessAllDownloadsAsync(' not in auto
assert 'FileSystemWatcher' not in code
print('PASS: cloud-only assistant; paid/custom model support; protected credentials; no automatic PDF OCR.')

# Table updates cannot acquire documents. Keep this guard independent of misleading legacy DTO names.
assert '.FindAsync(' not in auto and '.DownloadAsync(' not in auto
assert 'EnumeratePdfFiles' not in auto and 'GetArchivedPeriodsAsync' not in auto
assert 'new AutomaticReportService(_storage, _database, _digitalizer);' in code
assert 'RobotOverlayCanvas' in code and 'new AssistantRobot(' in code
robot = (root / 'src/VnFinanceExtractor.Desktop/AssistantRobot.cs').read_text()
assert 'CaptureMouse()' in robot and 'DoubleAnimationUsingKeyFrames' in robot
assert 'SystemParameters.ClientAreaAnimation' in robot
assert 'CopySessionFrom' in window and 'NewConversationRequested' in window
assert '_messages' in window and 'AddMessage(' in window
print('PASS: table-only updater cannot discover/download PDFs; global movable animated robot; separate chat with message bubbles and explicit starting context.')

# WPF Thickness accepts a uniform value or four sides, never the two-value CSS shorthand.
for source in (root / 'src/VnFinanceExtractor.Desktop').glob('*.cs'):
    for match in re.finditer(r'(?:Padding|Margin|BorderThickness)\s*=\s*new\(([^()]*)\)', source.read_text(encoding='utf-8-sig')):
        assert len(match.group(1).split(',')) in (1, 4), (source.name, match.group(0))
print('PASS: Desktop Thickness initializers use valid constructor arities.')

assert '_sideColumn' not in window, 'API settings must not occupy a permanent chat sidebar'
assert 'new AssistantSettingsWindow' in window and 'OpenSettings()' in window
assert 'SnapshotConversation()' in window and '_checkpoint' in window and 'RestoreConversation(' in window
assert 'researchTools: enabled' in window
research = (root / 'src/VnFinanceExtractor.Infrastructure/Services/AssistantResearchService.cs').read_text()
assert 'lookup_financial_data' in research and 'search_web' in research
assert 'DtdProcessing.Prohibit' in research and 'SaveBalanceSheetAsync' not in research
assert 'role = "tool"' in client and 'tool_result' in client and 'for (int round = 0; round < 4;' in client
assert 'public bool FreeOnly { get; set; } = false;' in client
print('PASS: separate gear settings; automatic conversation snapshots/recovery; cross-ticker/web tool rounds; paid API allowed by default.')
