"""Check the bilingual source or a staged/extracted release, including its Skill mirror."""
from pathlib import Path
from urllib.parse import unquote, urlsplit
from functools import cache
import re
import sys

root = Path(sys.argv[1] if len(sys.argv) > 1 else Path(__file__).parents[1]).resolve()
if not (root / "README.md").is_file():
    sys.exit(f"Missing README.md under {root}")
errors = []
pages = set()
links = anchors = 0
for folder in (root, root / "HeadlessSession", root / "skills/alongdesk"):
    if folder == root / "skills/alongdesk" and not folder.exists() and not (root / "alongdeskctl.exe").exists():
        continue
    if not (folder / "SKILL.md").is_file():
        errors.append(f"{folder}: missing SKILL.md")
    for pattern in ("README*.md", "SECURITY*.md", "THIRD_PARTY*.md", "SKILL.md", "docs/*.md"):
        pages.update(folder.glob(pattern))


@cache
def body(page):
    return re.sub(r"^(```|~~~).*?^\1[ \t]*$", "", page.read_text(encoding="utf-8-sig"), flags=re.M | re.S)


@cache
def ids(page):
    result = set(re.findall(r'<(?:a|h[1-6])\s+(?:id|name)="([^"]+)"', body(page)))
    for title in re.findall(r"^#{1,6}\s+(.+)$", body(page), re.M):
        title = re.sub(r"\[([^]]+)\]\([^)]+\)", r"\1", title)
        base = re.sub(r"[^\w -]", "", title.strip().lower()).replace(" ", "-")
        slug, n = base, 0
        while slug in result:
            n += 1
            slug = f"{base}-{n}"
        result.add(slug)
    return result


def zh(page):
    return page.name.endswith(".zh-CN.md")


for page in sorted(pages):
    text = body(page)
    name = page.relative_to(root)
    if page.name != "SKILL.md":
        other = page.with_name(page.name.removesuffix(".zh-CN.md") + ".md" if zh(page) else page.stem + ".zh-CN.md")
        if other not in pages or f"]({other.name})" not in text:
            errors.append(f"{name}: missing language link to {other.name}")
    if re.search(r"Desk2K\.dll|DeskView\.cpp|Full (?:does not support|has no|lacks) (?:a )?Worker|Full\s*(?:暂?不支持|不接入|没有|无)\s*Worker", page.read_text(encoding="utf-8"), re.I):
        errors.append(f"{name}: obsolete viewer or Worker claim")
    for label, raw in re.findall(r"\[([^\]\n]*)\]\(([^)\n]+)\)", text):
        if not raw.strip():
            errors.append(f"{name}: empty target for {label}")
            continue
        url = urlsplit(raw.split()[0])
        if url.scheme or url.netloc:
            continue
        links += 1
        target = (page.parent / unquote(url.path)).resolve() if url.path else page
        if not target.is_relative_to(root) or not target.exists():
            errors.append(f"{name}: missing {raw}")
            continue
        if url.fragment:
            anchors += 1
            if unquote(url.fragment) not in ids(target):
                errors.append(f"{name}: bad anchor {raw}")
        if target.suffix == ".md" and "SKILL.md" not in (target.name, page.name) and zh(page) != zh(target) and target != other:
            errors.append(f"{name}: wrong language {raw}")
print(f"{len(pages)} pages, {links} local links, {anchors} anchors, {len(errors)} errors")
if errors:
    sys.exit("\n".join(errors))
