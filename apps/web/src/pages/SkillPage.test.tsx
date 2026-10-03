import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { SkillPage } from './SkillPage';
import { textFile, writeDraft, readDraft } from '../editor/files';
import type { SkillFilesEditorProps } from '../components/SkillFilesEditor';

vi.mock('../components/SkillFilesEditor', () => ({
  SkillFilesEditor: ({ files, onChange, readOnly }: SkillFilesEditorProps) => (
    <textarea
      aria-label="Draft file"
      readOnly={readOnly}
      value={atob(files[0]?.contentBase64 ?? '')}
      onChange={(event) =>
        onChange(
          files.map((file, index) =>
            index === 0 ? { ...file, contentBase64: btoa(event.target.value) } : file,
          ),
        )
      }
    />
  ),
}));

beforeEach(() => sessionStorage.clear());
afterEach(() => vi.unstubAllGlobals());

it('retains an editable draft when the server deletes the skill and submits its old base into conflict', async () => {
  const files = [
    textFile('SKILL.md', 'draft body\r\n'),
    { relativePath: 'asset.bin', contentBase64: '/wAB', isExecutable: true },
  ];
  writeDraft('skill-one', {
    version: 1,
    baseRevisionId: 'old-revision',
    name: 'draft-name',
    files,
    operationId: 'stable-retry',
  });
  let deleted = false;
  let submitted: Record<string, unknown> | null = null;
  const fetchMock = vi.fn(async (input: string, init?: RequestInit) => {
    let payload: unknown;
    if (init?.method === 'POST') {
      submitted = JSON.parse(String(init.body)) as Record<string, unknown>;
      payload = {
        operationId: submitted.operationId,
        skillId: 'skill-one',
        revisionId: null,
        outcome: 'conflict',
        conflictId: 'conflict-one',
      };
    } else if (String(input).includes('/snapshot')) {
      payload = {
        skillId: 'skill-one',
        revisionId: deleted ? 'tombstone' : 'old-revision',
        name: 'original-name',
        isTombstone: deleted,
        files: deleted ? [] : files,
      };
    } else if (String(input).endsWith('/history')) {
      payload = { skillId: 'skill-one', revisions: [] };
    } else {
      payload = {
        skill: {
          skillId: 'skill-one',
          name: 'original-name',
          revisionId: deleted ? 'tombstone' : 'old-revision',
          isDeleted: deleted,
          updatedAt: '2026-10-03T00:00:00Z',
          description: 'fixture',
          validationStatus: 'valid',
        },
        files: [],
        provenance: null,
      };
    }
    return { ok: true, status: 200, json: async () => payload };
  });
  vi.stubGlobal('fetch', fetchMock);
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={['/skills/skill-one']}>
        <Routes>
          <Route path="/skills/:skillId" element={<SkillPage csrfToken="fixture-csrf" />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
  const user = userEvent.setup();
  await screen.findByRole('heading', { name: 'original-name' });
  deleted = true;
  await client.invalidateQueries({ queryKey: ['library'] });
  await screen.findByText(/The server has a newer revision/);
  const editor = screen.getByRole('textbox', { name: 'Draft file' });
  expect(editor).not.toHaveAttribute('readonly');
  expect(editor).toHaveValue('draft body\n');
  // The browser textarea displays CRLF as LF, while untouched submitted bytes remain original.
  expect(screen.getByRole('button', { name: 'Save' })).toBeEnabled();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await screen.findByText(/Your version was preserved as a conflict/);
  expect(submitted).toMatchObject({
    expectedBaseRevisionId: 'old-revision',
    name: 'draft-name',
    operationId: 'stable-retry',
    files,
  });
  expect(editor).toHaveValue('draft body\n');
  await waitFor(() => expect(readDraft('skill-one')?.files).toEqual(files));
  expect(screen.getByRole('button', { name: 'Save' })).toBeEnabled();
});
