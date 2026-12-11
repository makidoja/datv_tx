"""Write the text of a GitHub release page: which file to download, then that version's notes.

    python tools/release_body.py v1.3.7 body.md      (or with no file name: printed)

The notes are the section of RELEASE_NOTES.md whose heading names this version (up to the next "## " heading).
"""
import re
import sys

REPO = "https://github.com/makidoja/datv_tx"


def section(notes, version):
    lines = notes.splitlines()
    out, inside = [], False
    for line in lines:
        if line.startswith("## "):
            if inside:
                break
            if re.search(r"\bv?" + re.escape(version) + r"\b", line):
                inside = True
                continue
        if inside:
            out.append(line)
    return "\n".join(out).strip()


def main():
    if len(sys.argv) > 2:
        # write UTF-8 to the file whatever the console's code page is (Windows runners use cp1252)
        sys.stdout = open(sys.argv[2], "w", encoding="utf-8")
    elif hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    tag = sys.argv[1]
    ver = tag[1:] if tag.startswith("v") else tag
    notes = open("RELEASE_NOTES.md", encoding="utf-8").read()
    body = section(notes, ver) or "See RELEASE_NOTES.md."
    pre = re.search(r"-(alpha|beta|rc)", ver) is not None

    print("## Download\n")
    if pre:
        print("> **This is a test (pre-release) version.** For normal use, download the "
              "[latest release](%s/releases/latest).\n" % REPO)
    print("| Your computer | Download | |")
    print("|---|---|---|")
    print("| **Windows** (most people) | [`DatvTx-M0CKE-%s-Setup.exe`](%s/releases/download/%s/DatvTx-M0CKE-%s-Setup.exe) "
          "| Installer: run it, then start *DATV TX (M0CKE)* from the Start menu |" % (ver, REPO, tag, ver))
    print("| Windows, no install | [`DatvTx-M0CKE-%s-portable.zip`](%s/releases/download/%s/DatvTx-M0CKE-%s-portable.zip) "
          "| Unzip anywhere and run `DatvTx.exe` |" % (ver, REPO, tag, ver))
    print("| **Linux** (PC, 64-bit) | [`DatvTx-M0CKE-%s-linux-installer.run`](%s/releases/download/%s/DatvTx-M0CKE-%s-linux-installer.run) "
          "| Run `sh DatvTx-M0CKE-%s-linux-installer.run` (no sudo): adds it to your applications menu |" % (ver, REPO, tag, ver, ver))
    print("| Linux, no install | [`DatvTx-M0CKE-%s-x86_64.AppImage`](%s/releases/download/%s/DatvTx-M0CKE-%s-x86_64.AppImage) "
          "| `chmod +x` it and run it |" % (ver, REPO, tag, ver))
    print()
    print("Already using DATV TX? It tells you when a new version is out: just install over the old one, "
          "your settings and memories are kept. Help: press **HELP** in the app. "
          "Bugs: jim@m0cke.co.uk (attach the log file). Support: [ko-fi.com/m0cke](https://ko-fi.com/m0cke)\n")
    print("## What's new\n")
    print(body)
    print("\n*The Linux files are added a few minutes after the Windows ones. "
          "The `.tar.gz` holds the same as the Linux installer, for unpacking by hand.*")


if __name__ == "__main__":
    main()
    sys.stdout.flush()
