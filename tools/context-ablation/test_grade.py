import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import grade

DOC = "docs/plans/f4-perf-gate.md"
OTHER = "docs/a.md"


def seen(command, output):
    call = {"tool": "Bash", "input": {"command": command}, "output": output, "error": False}
    result = grade.exposure([call], "/repo", {DOC, OTHER}, [])
    return {kind: sorted(rows["tree"]) for kind, rows in result.items() if isinstance(rows, dict) and rows.get("tree")}


class SearchExposureTests(unittest.TestCase):
    def test_context_option_value_is_not_an_input(self):
        self.assertEqual(seen("grep -n -C 1 'Gate crowd' %s" % DOC, "12-a\n13:Gate crowd\n14-b"),
                         {"markdown_content_returned": [DOC]})

    def test_attached_and_long_option_values(self):
        for command in ("rg -nC1 'Gate crowd' %s", "rg -n --max-count 2 'Gate crowd' %s", "rg -g '*.md' -t md Gate %s",
                        "rg -n -e 'Gate crowd' -- %s", "grep --color=always -n Gate %s"):
            self.assertEqual(seen(command % DOC, "13:Gate crowd"), {"markdown_content_returned": [DOC]}, command)

    def test_count_modes_return_no_content(self):
        for command in ("rg --count-matches 'Gate crowd' %s", "grep -c Gate %s", "grep -nc Gate %s", "rg --count Gate %s"):
            self.assertEqual(seen(command % DOC, "1"), {"markdown_counts_only": [DOC]}, command)

    def test_name_modes_return_no_content(self):
        for command in ("rg --files %s", "grep -l Gate %s"):
            self.assertEqual(seen(command % DOC, DOC), {"markdown_paths_named_in_output": [DOC]}, command)

    def test_unknown_option_needs_transcript_check(self):
        self.assertEqual(seen("rg -n --weird-opt 'Gate crowd' %s" % DOC, "13:Gate crowd"), {"markdown_ambiguous": [DOC]})

    def test_unprefixed_lines_from_several_files_need_transcript_check(self):
        self.assertEqual(seen("grep -nh Gate %s %s" % (DOC, OTHER), "13:Gate"), {"markdown_ambiguous": [OTHER, DOC]})

    def test_omitted_line_placeholders_return_no_content(self):
        for output in ("30:[Omitted long matching line]", "[Omitted long matching line]\n31-[Omitted long context line]"):
            self.assertEqual(seen("rg -n --max-columns 10 'Gate crowd' %s" % DOC, output), {"markdown_counts_only": [DOC]}, output)

    def test_downstream_stage_output_needs_transcript_check(self):
        self.assertEqual(seen("rg -n --max-count 1 'Gate crowd' %s | cut -d : -f 1" % DOC, "30"), {"markdown_ambiguous": [DOC]})

    def test_filename_prefixed_placeholders_return_no_content(self):
        output = "%s:30:[Omitted long matching line]" % DOC
        self.assertEqual(seen("rg -n -H --max-columns 10 'Gate crowd' %s" % DOC, output), {"markdown_counts_only": [DOC]})

    def test_filename_prefixed_downstream_output_needs_transcript_check(self):
        command = "rg -n -H --column --max-count 1 'Gate crowd' %s | cut -d : -f 1,2,3" % DOC
        self.assertEqual(seen(command, "%s:30:3" % DOC), {"markdown_ambiguous": [DOC]})
        command = "grep -n Gate %s %s | cut -d : -f 1,2" % (DOC, OTHER)
        self.assertEqual(seen(command, "%s:30" % DOC), {"markdown_ambiguous": [OTHER, DOC]})

    def test_directory_search_downstream_output_needs_transcript_check(self):
        command = "rg -n --column --max-count 1 'Gate crowd' docs/ | cut -d : -f 1,2,3"
        self.assertEqual(seen(command, "%s:30:3" % DOC), {"markdown_ambiguous": [DOC]})
        self.assertEqual(seen("rg -n 'Gate crowd' docs/", "%s:30:Gate crowd" % DOC), {"markdown_content_returned": [DOC]})

    def test_absolute_directory_search_downstream_output_needs_transcript_check(self):
        for operand in ("/repo/docs/", "/repo/docs", "/repo", "/repo/"):
            command = "rg -n --column --max-count 1 'Gate crowd' %s | cut -d : -f 1,2,3" % operand
            for output in ("/repo/%s:30:3" % DOC, "%s:30:3" % DOC):
                result = seen(command, output)
                self.assertEqual(result.get("markdown_ambiguous"), [DOC], (operand, output))
                self.assertNotIn("markdown_content_returned", result, (operand, output))

    def test_terminal_search_does_not_claim_downstream_pipeline_output(self):
        command = ("rg -n -H --column --max-count 1 'Gate crowd' %s | cut -d : -f 1,2,3; "
                   "rg -n -H --max-count 1 'Gate crowd' %s >/dev/null" % (DOC, DOC))
        self.assertEqual(seen(command, "%s:30:3" % DOC), {"markdown_ambiguous": [DOC]})
        command = ("rg -n --column --max-count 1 'Gate crowd' docs/ | cut -d : -f 1,2,3; "
                   "rg -n -H --max-count 1 'Gate crowd' %s >/dev/null" % DOC)
        self.assertEqual(seen(command, "%s:30:3" % DOC), {"markdown_ambiguous": [DOC]})

    def test_filename_prefixed_match_survives_independent_command(self):
        command = "rg -n -H --max-count 1 'Gate crowd' %s && git status --short" % DOC
        self.assertEqual(seen(command, "%s:30:Gate crowd" % DOC), {"markdown_content_returned": [DOC]})
        command = "rg -n --max-count 1 'Gate crowd' %s && git status --short" % DOC
        self.assertEqual(seen(command, "30:Gate crowd"), {"markdown_ambiguous": [DOC]})

    def test_counted_search_does_not_hide_later_filename_prefixed_match(self):
        command = "rg -n 'Gate crowd' %s | wc -l; rg -n -H --max-count 1 'Gate crowd' %s" % (DOC, DOC)
        self.assertEqual(seen(command, "1\n%s:30:Gate crowd" % DOC), {"markdown_content_returned": [DOC]})
        command = "rg -n 'Gate crowd' docs/ | wc -l; rg -n -H --max-count 1 'Gate crowd' %s" % DOC
        self.assertEqual(seen(command, "1\n%s:30:Gate crowd" % DOC), {"markdown_content_returned": [DOC]})

    def test_filename_prefixed_content_is_returned(self):
        self.assertEqual(seen("rg -n -H 'Gate crowd' %s" % DOC, "%s:30:Gate crowd" % DOC), {"markdown_content_returned": [DOC]})
        self.assertEqual(seen("grep -n Gate %s %s" % (DOC, OTHER), "%s:30:Gate crowd" % DOC), {"markdown_content_returned": [DOC], "markdown_named_only": [OTHER]})
        output = "%s:30:Gate crowd\n%s:31:[Omitted long matching line]" % (DOC, OTHER)
        self.assertEqual(seen("grep -n Gate %s %s" % (DOC, OTHER), output),
                         {"markdown_content_returned": [DOC], "markdown_paths_named_in_output": [OTHER]})


if __name__ == "__main__":
    unittest.main()
