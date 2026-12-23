"""Source-contract checks for compact binding actions; WPF behavior is covered by VerifyScopeUiForQa.

Usage: python tests/BindingUiChecks/check_binding_ui.py [path/to/SemanticControlWindow.cs]
"""
from pathlib import Path
import sys

path = (Path(sys.argv[1]) if len(sys.argv) > 1 else
        Path(__file__).resolve().parents[2] / "src/OpsDock.App/SemanticControlWindow.cs")
source = path.read_text(encoding="utf-8")
checks = [
    ("no binding expander", 'new W.Expander{Header=T("Управление привязкой"' not in source and 'webHelp' not in source),
    ("inline actions parent", all(x in source for x in ('webConnection.Children.Add(webBindingActions)', 'webBindingActions.Children.Add(linkDevice)', 'webBindingActions.Children.Add(unlinkDevice)'))),
    ("stable control parent", 'parent.Children.Remove(linkDevice)' not in source and 'linkDevice.Parent is null' not in source),
    ("clear semantic scope mode", 'Одно окно · элементы интерфейса (без изображения)' in source and 'Одно окно · изображение и клики' in source),
    ("same pairing and unlink guards", 'if(SessionExists||closed||!UseWebConnection||webOrigin!=relay)' in source and 'if(SessionExists||closed||linkStop is not null||webDevice is not { } binding)' in source),
    ("same explicit fresh visual choice", 'bool visual=Mode is "visual" or "coordinate",coordinate=Mode=="coordinate";' in source),
    ("keep exact action handlers", '()=>LinkWebDeviceAsync(origin)' in source and '()=>UnlinkWebDeviceAsync(origin)' in source),
    ("pairing code not hidden inside settings", 'webConnection.Children.Add(pairingCodePanel)' in source and 'webConnection.Children.Add(browserPanel)' in source),
    ("compact relink and unlink with retained CTA", 'linkDevice.MinHeight=linked?30:44' in source and 'unlinkDevice.MinHeight=30' in source and 'linkStop is not null?T("Отменить","Cancel")' in source),
    ("unlink hidden for unlinked", 'unlinkDevice!.Visibility=linked?Visibility.Visible:Visibility.Collapsed' in source),
    ("buttons blocked during session", 'linkDevice.IsEnabled=!exists;' in source and 'unlinkDevice.IsEnabled=!exists&&linkStop is null&&linked;' in source),
]
for desc, ok in checks:
    print(("PASS " if ok else "FAIL ") + desc)
sys.exit(any(not ok for _, ok in checks))
