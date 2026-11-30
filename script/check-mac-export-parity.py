"""Report export-engine drift without copying source or altering either checkout."""
import argparse
import ast
from pathlib import Path

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--mac-root', type=Path, required=True)
args = parser.parse_args()
windows_root = Path(__file__).resolve().parents[1]


class PlatformHooks(ast.NodeTransformer):
    def visit_FunctionDef(self, node):
        previous = getattr(self, 'function', None)
        self.function = node.name
        result = self.generic_visit(node)
        self.function = previous
        return result

    def visit_Expr(self, node):
        # Windows uses a cancellation marker because hidden processes cannot
        # receive the Mac SIGTERM. Both paths unwind the same export cleanup.
        if ast.unparse(node).startswith(('process_control.check_cancelled(', 'check_cancelled(')):
            return None
        return self.generic_visit(node)



def parsed(relative, root):
    tree = PlatformHooks().visit(ast.parse((root/relative).read_text(encoding='utf-8')))
    return tree


windows = parsed('engine/vidistudio_engine.py', windows_root)
mac = parsed('engine/vidistudio_engine.py', args.mac_root)
def functions(tree):
    return {node.name: ast.dump(node, include_attributes=False) for node in tree.body if isinstance(node, ast.FunctionDef)}

wf, mf = functions(windows), functions(mac)
start = next(node.lineno for node in mac.body if isinstance(node, ast.FunctionDef) and node.name == 'commit_export')
end = next(node.lineno for node in mac.body if isinstance(node, ast.FunctionDef) and node.name == 'main')
names = {'run', 'run_export'} | {node.name for node in mac.body if isinstance(node, ast.FunctionDef) and start <= node.lineno < end}
drift = [name for name in sorted(names) if wf.get(name) != mf[name]]
for name in ('VIDEO_EXPORT_FORMATS', 'AUDIO_EXPORT_FORMATS', 'EXPORT_DUCKING_LEVEL'):
    def assignment(tree):
        return next((ast.dump(node, include_attributes=False) for node in tree.body if isinstance(node, ast.Assign)
                     and any(isinstance(target, ast.Name) and target.id == name for target in node.targets)), None)
    if assignment(windows) != assignment(mac): drift.append(name)
if ast.dump(parsed('engine/language_results.py', windows_root), include_attributes=False) != ast.dump(parsed('engine/language_results.py', args.mac_root), include_attributes=False):
    drift.append('language_results.py')
if ast.dump(parsed('engine/multitrack_exports.py', windows_root), include_attributes=False) != ast.dump(parsed('engine/multitrack_exports.py', args.mac_root), include_attributes=False):
    drift.append('multitrack_exports.py')
for module in ('youtube_playback', 'audio_sources', 'process_control'):
    path = f'engine/{module}.py'
    if ast.dump(parsed(path, windows_root)) != ast.dump(parsed(path, args.mac_root)):
        drift.append(path)
if drift:
    raise SystemExit('Export parity needs review: ' + ', '.join(drift))
print(f'PASS: {len(names)} shared export/progress functions, media formats, and ducking match Mac; playback-source checks and cancellation match.')
