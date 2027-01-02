"""Checks that stream_url() only accepts HTTPS trycloudflare hostnames."""
import os
import tempfile
import unittest
from pathlib import Path

import fuzzy_remote


class StreamUrlTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self._old = os.getcwd()
        os.chdir(self._tmp.name)

    def tearDown(self):
        os.chdir(self._old)
        self._tmp.cleanup()

    def write(self, text):
        Path("stream_url.txt").write_text(text)

    def test_accepts_https_subdomain(self):
        self.write("https://abcd.trycloudflare.com\n")
        self.assertEqual(fuzzy_remote.stream_url(), "https://abcd.trycloudflare.com")

    def test_accepts_default_https_port(self):
        self.write("https://abcd.trycloudflare.com:443/live")
        self.assertEqual(fuzzy_remote.stream_url(), "https://abcd.trycloudflare.com:443/live")

    def test_rejects_http(self):
        self.write("http://abcd.trycloudflare.com")
        self.assertIsNone(fuzzy_remote.stream_url())

    def test_rejects_lookalike_host(self):
        self.write("https://abcd.trycloudflare.com.attacker.example")
        self.assertIsNone(fuzzy_remote.stream_url())

    def test_rejects_substring_in_path(self):
        self.write("https://evil.example/.trycloudflare.com")
        self.assertIsNone(fuzzy_remote.stream_url())

    def test_rejects_apex_host(self):
        self.write("https://trycloudflare.com")
        self.assertIsNone(fuzzy_remote.stream_url())

    def test_rejects_userinfo(self):
        self.write("https://user:pass@abcd.trycloudflare.com")
        self.assertIsNone(fuzzy_remote.stream_url())

    def test_rejects_other_port(self):
        self.write("https://abcd.trycloudflare.com:8443")
        self.assertIsNone(fuzzy_remote.stream_url())

    def test_rejects_what_browsers_read_as_another_host(self):
        for url in ("https://evil.example\\.trycloudflare.com", "https://evil.example\t.trycloudflare.com",
                    "https://.trycloudflare.com", "https://evil.example#.trycloudflare.com"):
            self.write(url)
            self.assertIsNone(fuzzy_remote.stream_url(), url)

    def test_accepts_stream_and_report_keys(self):
        for url in ("https://ab-cd.trycloudflare.com/?k=a_b-1&r=c_d-2", "https://ab-cd.trycloudflare.com/report?k=c_d-2"):
            self.write(url)
            self.assertEqual(fuzzy_remote.stream_url(), url)

    def test_rejects_long_url(self):
        self.write("https://abcd.trycloudflare.com/" + ("a" * 256))
        self.assertIsNone(fuzzy_remote.stream_url())


if __name__ == "__main__":
    unittest.main()
