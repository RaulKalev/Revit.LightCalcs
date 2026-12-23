#!/usr/bin/env python3
"""Checks that the window speaks both its languages.

  - XAML: every text goes through {t:T '…'} and is in UI/Language/EstonianTexts.cs
  - C#: every text that the window can show is in EstonianTexts.cs (interpolated and joined texts as patterns with {0}, {1}…)
  - a translation uses only the places its English text has

Usage: scripts/textcheck.py          Exit code 1 when a text is missing.
       scripts/textcheck.py --wrap   First puts plain texts of the XAML into {t:T '…'} (also useful after a merge).

A text that needs no translation (a unit, a name, something only a developer sees) goes into SAME or DEVELOPER below.
"""
import glob
import html
import os
import re
import sys

ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..'))
TABLE = os.path.join(ROOT, 'UI', 'Language', 'EstonianTexts.cs')

# The same in every language
SAME = {'LightCalcs', 'DIALux', 'lx', 'm', '%', 'UGR', 'RG', '×', '3D', 'A4', 'A3', 'English', 'Eesti', 'cd/m²', 'lm', 'Segoe UI', 'Arial', 'E lx', 'Eesti keel', 'lm/W', 'W', 'h/a', '1920 px (Full HD)', '2560 px (QHD)', '3840 px (4K)'}

# Code whose texts reach the window
SOURCES = ['UI/*.cs', 'UI/Shortcuts/*.cs', 'UI/ViewModels/*.cs', 'UI/Converters/*.cs', 'Domain/RunPreflight.cs', 'Domain/TypeLightFile.cs', 'Domain/WallLineGroup.cs', 'Domain/IfcWallBuilder.cs',
           'Domain/QuantityRegistry.cs', 'Report/LightFileImport.cs', 'Compute/DirectIlluminanceEngine.cs', 'Compute/RoomLightingEngine.cs', 'Compute/LayoutSearch.cs',
           'Compute/SurfaceSceneBuilder.cs', 'Compute/UnavailableEngine.cs', 'Photometry/*.cs', 'Rendering/CyclesRunner.cs', 'Rendering/PhotoPicture.cs',
           'Rendering/PhotoRenderer.cs', 'Revit/LuminairePlacer.cs', 'Revit/LuminairePlacer.Dialux.cs', 'Dialux/DialuxExport.cs', 'Dialux/DialuxComparison.cs', 'Revit/TypeParameterStorage.cs', 'Revit/ProjectModelStorage.cs', 'Revit/LuminaireRotationStorage.cs',
           'Visualization/FilledRegionRenderer.cs', 'Visualization/ZoneDrawing.cs', 'Visualization/ZoneRenderer.cs', 'Visualization/SceneFurnisher.cs']

# Statements whose texts nobody reads in the window: logs, names of styles, Revit transactions, files
DEVELOPER_CONTEXT = re.compile(r'(case\s|\bLog|Debug\.WriteLine|SetResourceReference|FindResource|\bContains|StartsWith|EndsWith|IndexOf|Path\.Combine|'
                               r'DllImport|RegisterAttached|\bnew Transaction|InTransaction|SetDocumentation|ToString|nameof|new Guid|ShaderBytecode\.Compile|'
                               r'new InputElement|const string (SchemaName|JsonField|SavedField|ByField|FieldName|EngineId|HaloStyleName|RegionTypePrefix)|'
                               r'(SchemaName|JsonField|SavedField|ByField|FieldName|EngineId|NameEt|SyntheticTestLabel\w*|Key|RegionTypePrefix)\s*=|DefaultExt =|'
                               r'\bKeep)\(?[^;]*$')
DEVELOPER = {
    # stored data and names of files, formats and actions
    'LUMINAIRE', 'solid', 'glazing', 'door', 'partition', 'open', 'Detail lines', 'Picked', 'lighting', 'layout', ' (IFC)', 'Column {0}{1}', 'static', '.stf', '|*.stf', '|*.evo', 'ROOM.R{0}', 'Shaft', 'A room', 'STF placeholder {0}', '.ldt', '.ies', '.png', '.jpg', '.zip', '|*.ies;*.ldt;*.zip', 'https://luminaires.dialux.com/en', '/0/50/search/query/a231?ft={0}', 'The name is taken.', 'Export from ',
    'PDF (*.pdf)|*.pdf', '|*.ies;*.ldt', '|*.ifc', '|*.png', '|*.png;*.jpg;*.jpeg', 'INCLUDE', 'NONE', 'MORE', 'DESCRIPTION', 'CUDA', 'CPU', 'channels', 'dataWindow', 'compression',
    'missing', 'outdoors', 'Invert', 'explorer.exe', 'PageRun', 'Page{0}', 'Save', 'SwitchView',
    # the card test's log
    '{0} {1}, LightCalcs build {2}', 'could not be read: {0}', ', driver {0}.{1}.{2}.{3}', '{0}, {1} MB of its own{2}', 'Drawn by {0} (Direct3D {1})',
    'NOT drawn by a graphics card but by the processor ({0})',
    # parts of a text that is in the table whole
    'CaptionButton', 'CaptionCloseButton', ', {0} cannot be used', '. Grey luminaires give no light in this calculation', '; {0} identical copies not shown', ' is', 's are', ' or ', ', nor any above it.', 'average', 'uniformity', 'cylindrical', 'walls', 'ceiling',
    'This family is placed on a ceiling, and there is none {0} above the floor', '. The ceiling is at {0}: enter that as the mounting height.',
    # numbers with units only
    '{0} cm', '{0} m²', '{0}, {1} m²', '{0} m² · {1} {2}', ' · {0} m²', '{0} luminaire{1}{2}',
    ' centre line', 'Zone {0}{1}',
}
DEVELOPER_TEXT = re.compile(r'(Text|Surface|Accent|Status)\.\w+$|(Ctrl|Alt|Shift)\+|(Page|Scene)[A-Z]\w+$|(Left|Right|Up|Down|Home|End|Insert|Delete|Space| arrow)$|/select,|static const float|\ncbuffer|--background|Progress\\s|\[LightCalcs\]|\'\{0\}\' \{1\} m², \{2\} pts')

ATTRIBUTE = re.compile(r'(?<![\w.:])(Text|Content|Header|ToolTip|Title|Tag|AutomationProperties\.Name|AutomationProperties\.HelpText)="([^"{][^"]*)"')
SETTER = re.compile(r'(Property="(?:Text|ToolTip|Content|Header|AutomationProperties\.Name)"\s+Value)="([^"{][^"]*)"')
WRAPPED = re.compile(r"\{t:T '((?:(?!&apos;)[^'\\])*)'\}")   # no ' inside: the markup compiler refuses it, so ’ stands for it
ELEMENT_TEXT = re.compile(r'<(TextBlock|Run|Label|Button|ToggleButton|RadioButton|CheckBox|ComboBoxItem|GroupBox)((?:\s[^<>]*)?)>([^<>]*[^\W\d_]{2}[^<>]*)</\1>')


# ---------------------------------------------------------------- texts of C# code
ESCAPES = {'n': '\n', 'r': '\r', 't': '\t', '"': '"', '\\': '\\', '0': '\0', "'": "'"}
CHARACTER = re.compile(r"'(\\u[0-9a-fA-F]{4}|\\.|[^\\'])'")


def starts(s, i):
    return re.match(r'[$@]{0,2}"', s[i:i + 3])


def literal(s, i):
    """The string literal at s[i]: its parts (text, or ('code', …) for a value put in) and where it ends."""
    j, interpolated, verbatim = i, False, False
    while s[j] in '$@':
        interpolated |= s[j] == '$'
        verbatim |= s[j] == '@'
        j += 1
    j += 1
    parts, now = [], ''
    while s[j] != '"' or (verbatim and s[j + 1:j + 2] == '"'):
        c = s[j]
        if verbatim and c == '"':
            now += '"'
            j += 2
        elif c == '\\' and not verbatim:
            if s[j + 1] == 'u':
                now += chr(int(s[j + 2:j + 6], 16))
                j += 6
            else:
                now += ESCAPES[s[j + 1]]
                j += 2
        elif interpolated and c in '{}' and s[j + 1] == c:
            now += c
            j += 2
        elif interpolated and c == '{':
            k = operand_end(s, j + 1, '')
            parts += [now, ('code', s[j + 1:k], j + 1)]
            now, j = '', k + 1
        else:
            now += c
            j += 1
    return parts + [now], j + 1


def operand_end(s, k, stops):
    """Where an expression ends: at a closing bracket of an outer level, or at one of the stops on its own level."""
    depth = 0
    while k < len(s):
        if starts(s, k):
            k = literal(s, k)[1]
            continue
        m = CHARACTER.match(s, k)
        if m:
            k = m.end()
            continue
        if s[k] in '([{':
            depth += 1
        elif s[k] in ')]}':
            if depth == 0:
                return k
            depth -= 1
        elif depth == 0 and s[k] in stops:
            return k
        k += 1
    return k


def texts(s):
    """(position, text, what stands before it in its statement) of every text; joined ones as one, with {0}… for what is not a text."""
    found, i = [], 0

    def inner(parts):
        for p in parts:
            if isinstance(p, tuple):
                found.extend((p[2] + at, t, before) for at, t, before in texts(p[1]))

    while i < len(s):
        if s.startswith('//', i):
            i = s.find('\n', i) if s.find('\n', i) >= 0 else len(s)
        elif s.startswith('/*', i):
            i = s.index('*/', i) + 2
        elif CHARACTER.match(s, i):
            i = CHARACTER.match(s, i).end()
        elif starts(s, i):
            begin = i
            parts, i = literal(s, i)
            inner(parts)
            while True:
                plus = re.compile(r'\s*\+\s*').match(s, i)
                if not plus:
                    break
                k = plus.end()
                if starts(s, k):
                    more, i = literal(s, k)
                else:
                    i = operand_end(s, k, ';,:?+')
                    more = [('code', s[k:i], k)]
                inner(more)
                parts += more
            number, text = 0, ''
            for p in parts:
                if isinstance(p, tuple):
                    text += '{%d}' % number
                    number += 1
                else:
                    text += p
            statement = max(s.rfind(c, 0, begin) for c in ';{}') + 1
            found.append((begin, text, s[statement:begin]))
        else:
            i += 1
    return found


def places(text):
    return re.sub(r'\{\d+(:[^}]*)?\}', '{}', text)


def shape(text):
    """Patterns are compared without numbers, and without what joins them to the text around."""
    return re.sub(r'^[\s.]+', '', re.sub(r'(\{\})+$', '{}', places(text))).strip()


def read(path):
    with open(path, encoding='utf-8-sig') as f:
        return f.read()


def needs_translation(text):
    return re.search(r'[^\W\d_]{2}', re.sub(r'\{\d+(:[^}]*)?\}', '', text)) and text.strip() not in SAME


def wrap(text):
    def put(m):
        if not needs_translation(html.unescape(m.group(2))) or re.fullmatch(r'[a-z]{2}', m.group(2)):   # a language's code
            return m.group(0)
        return m.group(1) + "=\"{t:T '" + m.group(2).replace('&apos;', "'").replace("'", '’') + "'}\""

    def lift(m):
        element, attributes, inner = m.groups()
        name = 'Text' if element.endswith('TextBlock') else 'Content'
        if not re.search(r'\n', attributes):
            return f"<{element}{attributes} {name}=\"{' '.join(inner.split())}\" />"
        indent = re.search(r'\n( *)[^\n]*$', attributes).group(1)
        return f"<{element}{attributes}\n{indent}{name}=\"{' '.join(inner.split())}\" />"
    return SETTER.sub(put, ATTRIBUTE.sub(put, ELEMENT_TEXT.sub(lift, text)))


def main():
    problems, table = [], {}
    table_text = read(TABLE)
    for m in re.finditer(r'^\s*\["((?:[^"\\]|\\.)*)"\] = "((?:[^"\\]|\\.)*)",', table_text, re.M):
        key, value = (literal('"' + g + '"', 0)[0][0] for g in m.groups())
        if key in table:
            problems.append(f'EstonianTexts.cs: "{key}" is there twice')
        table[key] = value
        extra = set(re.findall(r'\{\d+\}', value)) - set(re.findall(r'\{\d+\}', key))
        if extra:
            problems.append(f'EstonianTexts.cs: the translation of "{key}" has {", ".join(sorted(extra))}, which the text does not have')
    known = {shape(k) for k in table}
    # A pattern of a whole text covers its last or first part, which the code adds to it
    known |= {shape(k[3:]) for k in table if k.startswith('{0}')} | {shape(k[:-3]) for k in table if re.search(r'\{\d\}$', k)}

    for path in sorted(glob.glob(os.path.join(ROOT, 'UI', '**', '*.xaml'), recursive=True)):
        name, text = os.path.relpath(path, ROOT), read(path)
        if '--wrap' in sys.argv:
            new = wrap(text)
            if new != text:
                if 'xmlns:t=' not in new:
                    new = re.sub(r'(\s+)(xmlns:x="[^"]+")', r'\1\2\1xmlns:t="clr-namespace:LightCalcs.UI.Language"', new, count=1)
                with open(path, encoding='utf-8') as f:
                    bom = f.read(1) == '\ufeff'
                with open(path, 'w', encoding='utf-8-sig' if bom else 'utf-8', newline='') as f:
                    f.write(new)
                text = new
        for pattern in (ATTRIBUTE, SETTER):
            for m in pattern.finditer(text):
                if needs_translation(html.unescape(m.group(2))) and not re.fullmatch(r'[a-z]{2}', m.group(2)):
                    problems.append(f"{name}:{text.count(chr(10), 0, m.start()) + 1}: \"{m.group(2)}\" is not in {{t:T '…'}} (scripts/textcheck.py --wrap does it)")
        for m in ELEMENT_TEXT.finditer(re.sub(r'<!--.*?-->', lambda c: re.sub(r'[^\n]', ' ', c.group(0)), text, flags=re.S)):
            problems.append(f'{name}:{text.count(chr(10), 0, m.start(3)) + 1}: "{m.group(3).strip()}" is the text of an element: give it as an attribute, in {{t:T}}')
        if len(re.findall(r"\{t:T ", text)) != len(WRAPPED.findall(text)):
            problems.append(f"{name}: a {{t:T '…'}} has a ' or \\ in its text; write ’ for '")
        for m in WRAPPED.finditer(text):
            t = html.unescape(m.group(1)).replace('’', "'")
            if t not in table and t not in SAME:
                problems.append(f'{name}:{text.count(chr(10), 0, m.start()) + 1}: no Estonian for "{t}"')

    for pattern in SOURCES:
        for path in sorted(glob.glob(os.path.join(ROOT, pattern))):
            name, code = os.path.relpath(path, ROOT), read(path)
            for at, t, before in texts(code):
                if not needs_translation(t) or DEVELOPER_CONTEXT.search(before) or t in DEVELOPER or DEVELOPER_TEXT.match(t):
                    continue
                if all(shape(line) in known or not needs_translation(line) for line in t.split('\n')):
                    continue
                problems.append(f'{name}:{code.count(chr(10), 0, at) + 1}: no Estonian for "{t[:200]}"')

    if problems:
        print('\n'.join(problems))
        print(f'{len(problems)} problem(s) with the texts')
        return 1
    print(f'Text checks passed ({len(table)} texts in Estonian)')
    return 0


if __name__ == '__main__':
    sys.exit(main())
