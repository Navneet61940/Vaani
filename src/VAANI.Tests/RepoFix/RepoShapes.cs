// RF2 2026-12-14: more GENERIC buggy repos of different shapes (never the SWE-bench instances): a long file, a multi-file bug, a class method bug, an
// off-by-one, and an issue that names a symbol deep in a package next to decoys. Used by the loop-control tests and the live check.
using System.Text;

namespace VAANI.Tests.RepoFix;

public static class RepoShapes
{
    public const string LongFileIssue = "parse_duration(\"1h30m\") returns 5400 seconds but parse_duration(\"2m\") returns 2 instead of 120: the minutes unit is not multiplied by 60.";

    /// <summary>A ~900-line module (many similar helpers); the bug is in parse_duration around line 600.</summary>
    public static RepoSandbox LongFile()
    {
        var s = RepoSandbox.Empty("long");
        var sb = new StringBuilder("\"\"\"Text and time helpers.\"\"\"\nimport re\n\n\n");
        for (var i = 0; i < 70; i++)
            sb.Append($"def helper_{i:00}(value):\n    \"\"\"Helper number {i}.\"\"\"\n    if value is None:\n        return None\n    text = str(value).strip()\n    return text[:{i + 5}]\n\n\n");
        sb.Append("_UNIT = re.compile(r\"(\\d+)([hms])\")\n\n\n");
        sb.Append("def parse_duration(text):\n    \"\"\"'1h30m10s' -> seconds.\"\"\"\n    total = 0\n    for number, unit in _UNIT.findall(text):\n        n = int(number)\n        if unit == \"h\":\n            total += n * 3600\n        elif unit == \"m\":\n            total += n\n        else:\n            total += n\n    return total\n\n\n");
        for (var i = 70; i < 110; i++)
            sb.Append($"def helper_{i:000}(value):\n    \"\"\"Helper number {i}.\"\"\"\n    return str(value).upper()[:{i}]\n\n\n");
        s.Write("timetools/__init__.py", "");
        s.Write("timetools/text.py", sb.ToString());
        s.Write("tests/test_text.py", "from timetools.text import parse_duration\n\n\ndef test_hours():\n    assert parse_duration('2h') == 7200\n\n\ndef test_seconds():\n    assert parse_duration('9s') == 9\n");
        return s;
    }

    public const string MultiFileIssue = "Requests time out immediately: Client() uses DEFAULT_TIMEOUT from settings, which is in milliseconds (30000), but the client passes it to wait() that expects seconds. The setting should be 30 seconds and its name and docs should say seconds.";

    /// <summary>The fix needs two files (settings.py value + client.py use).</summary>
    public static RepoSandbox MultiFile()
    {
        var s = RepoSandbox.Empty("multi");
        s.Write("netlib/__init__.py", "from .client import Client\n");
        s.Write("netlib/settings.py", "# timeouts in milliseconds\nDEFAULT_TIMEOUT = 30000\nRETRIES = 3\n");
        s.Write("netlib/client.py", "from . import settings\nfrom .waiting import wait\n\n\nclass Client:\n    def __init__(self, timeout=None):\n        self.timeout = timeout if timeout is not None else settings.DEFAULT_TIMEOUT\n\n    def fetch(self, job):\n        return wait(job, self.timeout)\n");
        s.Write("netlib/waiting.py", "def wait(job, seconds):\n    \"\"\"Waits at most `seconds` seconds.\"\"\"\n    return job(seconds)\n");
        s.Write("tests/test_client.py", "from netlib import Client\n\n\ndef test_explicit_timeout():\n    assert Client(timeout=5).timeout == 5\n");
        return s;
    }

    public const string ClassMethodIssue = "Inventory.remove(\"apple\", 2) when 5 apples are in stock leaves 5 apples: the count never goes down. Removing more than in stock should raise ValueError.";

    public static RepoSandbox ClassMethod()
    {
        var s = RepoSandbox.Empty("classm");
        s.Write("store/__init__.py", "from .inventory import Inventory\n");
        s.Write("store/inventory.py",
            "class Inventory:\n    def __init__(self):\n        self._stock = {}\n\n    def add(self, name, count=1):\n        self._stock[name] = self._stock.get(name, 0) + count\n\n"
            + "    def remove(self, name, count=1):\n        have = self._stock.get(name, 0)\n        if count > have:\n            raise ValueError(f\"only {have} {name} in stock\")\n        self._stock[name] = have\n\n"
            + "    def count(self, name):\n        return self._stock.get(name, 0)\n");
        s.Write("tests/test_inventory.py", "from store import Inventory\n\n\ndef test_add():\n    inv = Inventory()\n    inv.add('apple', 5)\n    assert inv.count('apple') == 5\n");
        return s;
    }

    public const string OffByOneIssue = "chunks([1, 2, 3, 4, 5], 2) returns [[1, 2], [3, 4]] and loses the last element 5; it should return [[1, 2], [3, 4], [5]].";

    public static RepoSandbox OffByOne()
    {
        var s = RepoSandbox.Empty("offby1");
        s.Write("listutil.py", "def chunks(items, size):\n    \"\"\"Split items into lists of at most `size` elements.\"\"\"\n    out = []\n    for start in range(0, len(items) - size + 1, size):\n        out.append(items[start:start + size])\n    return out\n\n\ndef flatten(lists):\n    return [x for l in lists for x in l]\n");
        s.Write("test_listutil.py", "from listutil import chunks, flatten\n\n\ndef test_even():\n    assert chunks([1, 2, 3, 4], 2) == [[1, 2], [3, 4]]\n\n\ndef test_flatten():\n    assert flatten([[1], [2, 3]]) == [1, 2, 3]\n");
        return s;
    }

    public const string SymbolIssue = "`normalize_email()` keeps upper-case letters in the domain: normalize_email(\"Ann@Example.COM\") gives \"ann@Example.COM\" but should give \"ann@example.com\".";

    /// <summary>The named function lives deep in a package; decoy files mention emails too.</summary>
    public static RepoSandbox SymbolNamed()
    {
        var s = RepoSandbox.Empty("symbol");
        s.Write("app/__init__.py", "");
        s.Write("app/users/__init__.py", "");
        s.Write("app/users/models.py", "class User:\n    def __init__(self, email):\n        self.email = email  # stored as given\n");
        s.Write("app/utils/__init__.py", "");
        s.Write("app/utils/text/__init__.py", "");
        s.Write("app/utils/text/emails.py", "def normalize_email(address):\n    \"\"\"Lower-case the local part and the domain.\"\"\"\n    local, _, domain = address.strip().partition(\"@\")\n    return local.lower() + \"@\" + domain\n\n\ndef is_email(text):\n    return \"@\" in text\n");
        s.Write("app/mail/send.py", "def send(email, body):\n    # emails are normalized elsewhere\n    return (email, body)\n");
        s.Write("docs/emails.md", "Emails are normalized before saving.\n");
        s.Write("tests/test_emails.py", "from app.utils.text.emails import is_email\n\n\ndef test_is_email():\n    assert is_email('a@b')\n");
        return s;
    }
}
