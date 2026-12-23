#!/usr/bin/env python3
"""Validate the static GitHub Pages showcase under site/."""

from __future__ import annotations

import re
import sys
from html.parser import HTMLParser
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SITE = ROOT / "site"
REQUIRED = [
    SITE / "index.html",
    SITE / "styles.css",
    SITE / "app.js",
    SITE / ".nojekyll",
    SITE / "assets" / "favicon.svg",
    SITE / "assets" / "home-en.png",
    SITE / "assets" / "home-ko.png",
    SITE / "assets" / "sidebar-en.png",
    SITE / "assets" / "sidebar-ko.png",
]
CSS_URL = re.compile(r"""url\((['"]?)([^'")]+)\1\)""")
JS_ASSET = re.compile(r"""["'](assets/[^"']+)["']""")


class LinkParser(HTMLParser):
    def __init__(self) -> None:
        super().__init__()
        self.refs: list[str] = []

    def handle_starttag(self, tag: str, attrs: list[tuple[str, str | None]]) -> None:
        mapping = dict(attrs)
        for key in ("href", "src"):
            value = mapping.get(key)
            if value:
                self.refs.append(value)


def is_local(ref: str) -> bool:
    return not (
        ref.startswith(("http://", "https://", "mailto:", "data:", "#"))
        or ref.startswith("//")
    )


def resolve(base: Path, ref: str) -> Path:
    clean = ref.split("#", 1)[0].split("?", 1)[0]
    return (base / clean).resolve()


def main() -> int:
    errors: list[str] = []
    for path in REQUIRED:
        if not path.is_file():
            errors.append(f"missing required file: {path.relative_to(ROOT)}")

    html_path = SITE / "index.html"
    if html_path.is_file():
        parser = LinkParser()
        parser.feed(html_path.read_text(encoding="utf-8"))
        for ref in parser.refs:
            if not is_local(ref):
                continue
            target = resolve(SITE, ref)
            if not str(target).startswith(str(SITE.resolve())):
                errors.append(f"index.html escapes site/: {ref}")
            elif not target.is_file():
                errors.append(f"index.html missing local file: {ref}")

    css_path = SITE / "styles.css"
    if css_path.is_file():
        for _, ref in CSS_URL.findall(css_path.read_text(encoding="utf-8")):
            if is_local(ref) and not resolve(SITE, ref).is_file():
                errors.append(f"styles.css missing local file: {ref}")

    js_path = SITE / "app.js"
    if js_path.is_file():
        text = js_path.read_text(encoding="utf-8")
        for ref in JS_ASSET.findall(text):
            if not (SITE / ref).is_file():
                errors.append(f"app.js missing local file: {ref}")
        for needle in (
            "https://github.com/rrumo/ezgmhub/releases/latest",
            "assets/home-en.png",
            "assets/home-ko.png",
            "assets/sidebar-en.png",
            "assets/sidebar-ko.png",
        ):
            haystack = html_path.read_text(encoding="utf-8") + text
            if needle not in haystack:
                errors.append(f"expected reference missing: {needle}")

    readme_refs = [
        (ROOT / "README.md", "docs/images/home-en.png"),
        (ROOT / "README.md", "docs/images/sidebar-en.png"),
        (ROOT / "README.md", "src/frontend/public/favicon.svg"),
        (ROOT / "README.ko.md", "docs/images/home-ko.png"),
        (ROOT / "README.ko.md", "docs/images/sidebar-ko.png"),
        (ROOT / "README.ko.md", "src/frontend/public/favicon.svg"),
    ]
    for readme, rel in readme_refs:
        if not (ROOT / rel).is_file():
            errors.append(f"{readme.name} image missing: {rel}")
        elif rel not in readme.read_text(encoding="utf-8"):
            errors.append(f"{readme.name} does not reference {rel}")

    pages = "https://rrumo.github.io/ezgmhub/"
    for readme in (ROOT / "README.md", ROOT / "README.ko.md"):
        if pages not in readme.read_text(encoding="utf-8"):
            errors.append(f"{readme.name} does not link the GitHub Pages showcase")

    if errors:
        print("Showcase validation failed:")
        for item in errors:
            print(f"  - {item}")
        return 1

    print("Showcase site, assets, and README links look valid.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
