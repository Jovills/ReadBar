#!/usr/bin/env python3
"""Writes ReadBar/update.txt: the list of files ReadBar's updater keeps in sync.
Run it before every commit that changes anything in the ReadBar folder."""
import hashlib, os, sys, datetime, re
root = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), '..', 'ReadBar')
root = os.path.abspath(root)
lines = []
for dp, dn, fn in os.walk(root):
    dn.sort()
    for f in sorted(fn):
        rel = os.path.relpath(os.path.join(dp, f), root).replace(os.sep, '/')
        if rel == 'update.txt' or f.endswith(('.rbnew', '.rbold')):
            continue
        h = hashlib.sha256(open(os.path.join(dp, f), 'rb').read()).hexdigest()
        lines.append(f"{h} {os.path.getsize(os.path.join(dp, f))} {rel}")
src = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'src', 'ReadBar', 'App.cs')
m = re.search(r'public const string Version = "([^"]+)"', open(src, encoding='utf-8-sig').read()) if os.path.exists(src) else None
version = m.group(1) if m else datetime.datetime.now().strftime('%Y.%m.%d.%H%M')
with open(os.path.join(root, 'update.txt'), 'w', encoding='utf-8', newline='\n') as out:
    out.write("# ReadBar update list - made by tools/make_manifest.py\n")
    out.write(f"version={version}\n")
    out.write("\n".join(lines) + "\n")
print(f"update.txt: version {version}, {len(lines)} files")
