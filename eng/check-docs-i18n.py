"""Validate localized MiniRP documentation with Python 3."""
from pathlib import Path
from functools import lru_cache
import re
import sys
import unicodedata
from urllib.parse import unquote, urlsplit

ROOT = Path(__file__).resolve().parents[1]
DOCS = ROOT / "docs"
LANGUAGES = ("zh-CN", "zh-TW", "en", "ja", "ko", "es", "fr", "de")
SWITCHER = re.compile(r"<!-- doc-languages -->(.*?)<!-- /doc-languages -->", re.S)
LINK = re.compile(r'\]\(([^)\s]+)\)|\bsrc="([^"]+)"')
IMAGE = re.compile(r'!\[[^\]]*\]\(([^)\s]+)\)|<img\b[^>]*?\bsrc="([^"]+)"')


def localized(source, language):
    if language == "zh-CN":
        return source
    if source.parent == ROOT:
        return ROOT / f"README.{language}.md"
    return DOCS / "i18n" / language / source.relative_to(DOCS)


def prose(markdown):
    fence = None
    for line in markdown.splitlines():
        marker = re.match(r"^\s*(`{3,}|~{3,})", line)
        if marker:
            if fence is None:
                fence = marker[1]
            elif marker[1].startswith(fence):
                fence = None
        elif fence is None:
            yield re.sub(r"(`+).*?\1", "", line)


@lru_cache(maxsize=None)
def anchors(page):
    found = set()
    for line in page.read_text(encoding="utf-8").splitlines():
        found.update(re.findall(r'<a\s+(?:id|name)="([^"]+)"', line))
        heading = re.match(r"^#{1,6}\s+(.+)", line)
        if heading:
            title = heading[1].lower().replace(" ", "-")
            base = "".join(c for c in title if c in "-_" or unicodedata.category(c)[0] in "LMN")
            name, index = base, 0
            while name in found:
                index += 1
                name = f"{base}-{index}"
            found.add(name)
    return found


def check():
    sources = [ROOT / "README.md"]
    sources.extend(p for p in sorted(DOCS.rglob("*.md"))
                   if "i18n" not in p.relative_to(DOCS).parts)
    problems = []
    for source in sources:
        siblings = {localized(source, language) for language in LANGUAGES}
        original = source.read_text(encoding="utf-8")
        examples = [left or right for left, right in IMAGE.findall(original)]
        for language in LANGUAGES:
            page = localized(source, language)
            label = page.relative_to(ROOT).as_posix()
            if not page.is_file():
                problems.append(f"{label}: missing page")
                continue
            body = page.read_text(encoding="utf-8")
            if source.parent == ROOT:
                expected = [url.replace("docs/screenshots/", f"docs/screenshots/{language}/")
                            if language != "zh-CN" else url for url in examples]
                if [left or right for left, right in IMAGE.findall(body)] != expected:
                    problems.append(f"{label}: screenshot references do not match this language")
            switches = SWITCHER.findall(body)
            destinations = {
                (page.parent / unquote(match[1])).resolve()
                for switch in switches for match in LINK.finditer(switch) if match[1]
            }
            if len(switches) != 1 or destinations != siblings - {page}:
                problems.append(f"{label}: incomplete language switcher")
            for line in prose(SWITCHER.sub("", body)):
                for match in LINK.finditer(line):
                    target = urlsplit(match[1] or match[2])
                    if target.scheme or target.netloc:
                        continue
                    path = (page.parent / unquote(target.path)).resolve() if target.path else page
                    if not path.exists():
                        problems.append(f"{label}: missing {match[0]}")
                    elif target.fragment and path.suffix == ".md" and unquote(target.fragment) not in anchors(path):
                        problems.append(f"{label}: missing anchor {target.fragment}")
    return len(sources), problems


if __name__ == "__main__":
    count, problems = check()
    if problems:
        print("\n".join(problems), file=sys.stderr)
        sys.exit(1)
    print(f"Verified {count} pages in {len(LANGUAGES)} languages.")
