"""Check the split view against temporary SQLite databases; never access real chat records."""
import json
import os
from pathlib import Path
import sqlite3
import subprocess
from tempfile import TemporaryDirectory
import unittest

CHECKS = Path(__file__).resolve().parents[1] / 'Checks.exe'


class SplitChat(unittest.TestCase):
    def setUp(self):
        self.tmp = TemporaryDirectory()
        self.home = Path(self.tmp.name)
        (self.home / 'sessions').mkdir()
        self.state = sqlite3.connect(self.home / 'state_5.sqlite')
        self.routes = sqlite3.connect(self.home / '.codex-global-state.sqlite')
        self.state.execute('create table threads(id, name, title, source, archived, rollout_path, attached_thread_parent_id)')
        self.routes.execute('create table settings(scope, key, value)')
        self.add('main', None, 111)
        self.add('child1', 'main', 222)
        self.add('child2', 'main', 333)
        self.add('child3', 'main', None)
        self.add('unrelated', 'different-root', 444)
        self.activate('child1')

    def tearDown(self):
        self.state.close()
        self.routes.close()
        self.tmp.cleanup()

    def add(self, key, parent, n):
        p = self.home / 'sessions' / (key + '.jsonl')
        data = '' if n is None else json.dumps(dict(timestamp='2026-01-01T00:00:00.000Z',
            type='token_usage_record', payload=dict(thread_id=key, turn_id='turn',
            response_id='reply', usage=dict(output_tokens=n), turn_token_usage=dict(output_tokens=n))),
            separators=(',', ':')) + '\n'
        p.write_text(data, encoding='utf-8')
        self.state.execute("insert into threads values(?,'Shared','Shared','vscode',0,?,?)", (key, str(p), parent))
        self.state.commit()

    def activate(self, child, kind='local-side-chat', opened=True):
        config = dict(topology=dict(tabsHidden=False, right=dict(open=opened, activeTabId='tab:'+child)),
                      routes=[dict(tabId='tab:'+key, kind=kind, params=dict(attached=True, hostId='local',
                         sourceConversationId='main', conversationId=key))
                          for key in ['child1','child2','child3','unrelated']])
        self.routes.execute('delete from settings')
        self.routes.execute("insert into settings values('atom','thread-tab-routes-v1:main',?)",(json.dumps(config),))
        self.routes.commit()

    def check_pair(self, expected):
        result=json.loads(subprocess.check_output([CHECKS,'--resolve','Shared'],
                          env=dict(os.environ,CODEX_HOME=str(self.home)), timeout=10))
        self.assertEqual((result['mainOutput'],result['sideOutput']), expected)
        return result

    def test_independent_and_changed(self):
        self.check_pair((111,222))
        self.activate('child2')
        self.check_pair((111,333))
        self.activate('child3')
        self.assertEqual(self.check_pair((111,None))['side'],'waiting_for_usage')

    def test_closed_browser_mismatched_or_unavailable(self):
        self.activate('child1',opened=False)
        self.check_pair((111,None))
        self.activate('child1',kind='browser')
        self.check_pair((111,None))
        self.activate('unrelated')
        self.check_pair((111,None))
        self.routes.execute('delete from settings')
        self.routes.commit()
        self.check_pair((111,None))

    def test_two_distinct_roots_with_same_title_are_ambiguous(self):
        self.add('duplicate-root',None,555)
        self.check_pair((None,None))

    def test_renamed_child_resolves_by_active_id(self):
        self.state.execute("update threads set name='own title' where id='child1'")
        self.state.commit()
        self.check_pair((111,222))


if __name__=='__main__':
    unittest.main(verbosity=2)
