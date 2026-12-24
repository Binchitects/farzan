# Company knowledge

The chat searches the company's own documents: GitLab wikis and issues,
GitHub and Gitea, Confluence, Jira, Notion, SharePoint and OneDrive, WebDAV
folders, S3 buckets, folders, websites, feeds and uploaded files. Each person finds
only what they may read, with the title and link to cite. Core Intel stays the
code path; this is the documents path.

The same store also feeds **retrieval**: a chat's long files and an assistant's
files go to the model as the passages that match each question, not their
first part ([below](#long-files-and-assistants)).

## What it needs

- **The embedder**: the `embed` module (llama.cpp with nomic-embed-text, the
  one Core Intel uses). The app finds it by its name on the stack's network, as it
  finds every module. Without it there is no company knowledge: Admin →
  Knowledge says so, the tool is not offered, and files go into answers as
  before.
- **Postgres with pgvector**: the stack's image has it, and the app turns the
  extension on by itself. On a Postgres without it, the comparison runs in
  plain SQL: the same answers, slower.
- For GitLab sources, **the GitLab bot** (Settings → Automations: GitLab
  address and bot token). Its token needs `api` (or `read_api`) and Reporter
  in the projects. It is never Core Intel's token.
- For Confluence and SharePoint sources, **APP_DATA_KEY**: their token or
  client secret is stored encrypted with it, as the other secrets are.

## Sources

Admin → Knowledge → **Add a source**. Each source is read at once, then again
every **Read sources again every** (Settings → Company knowledge, an hour).
**Sync now** reads it at once. Only what changed is embedded again, and what
is gone is removed, unless part of the source could not be read (then nothing
is removed that time).

| Kind | What is read | Who may read it |
|---|---|---|
| **GitLab** | A project, or every project of a group and its subgroups (not archived ones): the wiki pages, and the issues with their comments. Confidential issues and internal notes never. | Each project's members in GitLab: active, Guest and up, inherited ones too. |
| **Files uploaded here** | Files you drop on the source (**Files**), a whole folder with its folders' names too: every kind below ([Files and what is read](#files-and-what-is-read)), a zip archive's files each as a document of its own. Up to 200 MB a file; kept in the database, so backups carry them. | The groups you choose (or everyone, or admins), as rules on the source. |
| **Folder** | Every file under a folder mounted below `/knowledge` (subfolders too), read as uploaded files are. Hidden files and folders and links are skipped; files over 50 MB too. | The groups you choose (or everyone, or admins), as rules on the source. |
| **Website** | Pages reached from the first page through their links, on its hosts only (or the hosts you list), up to **Most pages** (200; at most 2,000), minding the site's `robots.txt`. PDFs and documents linked from it too. | The groups you choose (or everyone, or admins), as rules on the source. |
| **Confluence** | Cloud, or Data Center and Server: the spaces you list, or every space the account may read; their pages, and their blog posts if you choose. | Whoever may view the space and the page in Confluence, read restrictions included ([below](#confluence)). Where Confluence does not tell, the groups you choose. |
| **SharePoint** | Sites and document libraries (a OneDrive too) by their addresses: their files (Word, PowerPoint, Excel, PDF, text, Markdown and the rest the chat reads), and the sites' pages if you choose. | Each file's permissions in SharePoint ([below](#sharepoint-and-onedrive)). Where Graph cannot tell, the groups you choose. |
| **GitHub or Gitea** | Repositories (`owner/repo` a line, or `owner` for all of an organisation's or a person's, not archived ones): their documentation on the default branch (Markdown, reStructuredText, AsciiDoc and text files anywhere, every file under `docs/` or `doc/`), not their code; their issues with their comments if you choose, not pull requests. GitHub Enterprise and Gitea or Forgejo by their API's address. | The host's own: a public repository everyone, a private one its collaborators ([below](#source-permissions-github-gitea-jira-notion)). Where the host does not tell, the groups you choose. |
| **Jira** | Cloud, or Data Center: the issues of the projects you list (or every project the account may browse), each with its description, status, people and comments, linked to the issue. | Whoever may browse the project in Jira ([below](#source-permissions-github-gitea-jira-notion)). Where Jira does not tell, and for issues under a security level, the groups you choose. |
| **Notion** | The pages shared with an internal integration, their blocks' text two levels deep. | The groups you choose, narrowed to the Notion workspace's members: Notion's API does not say who may open a page ([below](#source-permissions-github-gitea-jira-notion)). |
| **WebDAV** | A folder of Nextcloud, ownCloud, a NAS or any WebDAV server, its subfolders too, read as uploaded files are. | The groups you choose (or everyone, or admins). |
| **S3 bucket** | Amazon S3, MinIO, Ceph, Wasabi or R2: the objects under a prefix, read as uploaded files are; every request signed (Signature Version 4). | The groups you choose (or everyone, or admins). |
| **Feeds** | RSS and Atom feeds: each item a document, with its title, date, link and text. | The groups you choose (or everyone, or admins). |

Each card shows the state of the last sync (synced, syncing, failed, or
synced with problems), why it failed, how many documents and passages the
source holds, when it was last read, and who may read it: for Confluence and
SharePoint, what the last sync could mirror and where the groups you chose
read instead. **Documents** lists what it holds, with links. **Settings**
changes a source (its kind stays); a change to what it reads syncs it again.

Every add, change, sync now and removal is in the audit log
(`knowledge.add`, `knowledge.change`, `knowledge.sync`, `knowledge.remove`).

### GitLab

- People are matched to GitLab accounts **by username**, as Core Intel does: a
  person's user name here is their GitLab username (case does not matter).
- A project's members are read at every sync and every 15 minutes besides:
  someone who leaves a project stops finding its documents within 15 minutes.
  A members list that could not be read for a day no longer counts.
- Admins get nothing from a project they are not members of: GitLab's rights
  apply to everyone.
- A project whose last activity has not moved since it was read is not read
  again; once a day it is (GitLab records activity at most hourly). An issue
  is embedded again when its `updated_at` moves, a wiki page when its text or
  title changes.

### Confluence

1. Make an account that only reads: a user with view permission on the
   spaces to read (Data Center: and "Can use"). It needs no admin rights.
2. Its secret:
   - **Cloud**: an API token of that account (id.atlassian.com → Security →
     API tokens). The source takes the site's address
     (`https://your-site.atlassian.net`), the account's email and the token
     (sent as Basic).
   - **Data Center and Server**: a personal access token of that account
     (its profile → Personal Access Tokens; Confluence 7.9 and later). The
     source takes Confluence's address (with its path, if it has one:
     `https://wiki.example.com/confluence`), no email, and the token (sent as
     Bearer).
3. **Spaces**: their keys, comma separated (`ENG, HR`). Empty: every global
   space the account may read (not personal spaces; list one by its key,
   `~jane`, to read it).
4. **Test connection** says who the account is, which spaces it may read,
   and whether Confluence shows it who may view them.

What is read: each page (and blog post, if chosen) as text with its
headings (Confluence's storage format: headings, lists, tables, code blocks;
macros' settings and pictures left out), its title, link and version. Every
sync lists the spaces' pages with their versions and restrictions (50 a
request) and reads the text only of pages whose version moved. A page that
is deleted goes. A listing that fails part way keeps every page of that
space as it was.

Who may read, mirrored from Confluence at every sync:

- **Who may view the space**: its users, and every member of its groups
  (read from Confluence), from the space's permissions. Anonymous access
  makes it everyone's.
- **Read restrictions**: a restricted page, and every page under it, is read
  only by people who pass each restriction (its own and its ancestors'),
  besides viewing the space. A restriction on an ancestor that is not a page
  (a folder) is read for itself; one that cannot be read leaves the page out.
- **People are matched** by their email (Cloud) or username (Data Center): a
  person here whose email, or user name, is the Confluence account's.
- Someone who loses access stops finding the space at the next sync. If
  Confluence cannot be read for a day past the sync's schedule, its people
  no longer count.

What is not mirrored, and goes to **Where Confluence cannot tell** (admins
only unless you choose; it applies at once, without a sync):

- A space whose permissions Confluence does not show the account (some Data
  Center versions do not, through the REST API): its pages are read by the
  groups you chose. The card says which spaces.
- People Confluence names without an email (Cloud shows it only when the
  person's profile lets anyone see it) and groups whose members cannot be
  listed: the space is read by the groups you chose too. In a page
  restriction they are left out: they do not find that page.
- Space roles and admins' rights to see everything: only view permissions and
  read restrictions count.

The REST API used is the one Cloud and Data Center share (`/rest/api`:
`space`, `space/{key}?expand=permissions`, `content/search` with CQL,
`content/{id}?expand=body.storage`, `content/{id}/restriction/byOperation/read`,
the group member listings and `user/current`).

### SharePoint and OneDrive

Through Microsoft Graph, as an app of the company's Microsoft Entra tenant:

1. Microsoft Entra ID → App registrations → **New registration** (single
   tenant, no redirect address).
2. **API permissions** → Microsoft Graph → **Application permissions**:
   - **Sites.Read.All**: every site and OneDrive. Or **Sites.Selected**, and
     grant the app read on each site to read (Graph's
     `POST /sites/{id}/permissions`, or PnP's
     `Grant-PnPAzureADAppSitePermission`).
   - **User.Read.All** (optional): lets a file shared with someone Graph
     names only by their ID be matched by their email.

   Then **Grant admin consent**.
3. **Certificates & secrets** → a client secret. Note when it expires: the
   sync fails with Entra's reason after that, until you put a new one in
   **Settings**.
4. The source takes the tenant's ID (or its domain), the app's client ID and
   secret, and the sites or libraries, one address a line:
   `https://contoso.sharepoint.com/sites/engineering` reads all its document
   libraries (and its pages, if chosen);
   `https://contoso.sharepoint.com/sites/engineering/Shared Documents` (or
   that library's page in the browser) reads that library only. A OneDrive
   is `https://contoso-my.sharepoint.com/personal/jane_contoso_com/Documents`.
5. **Test connection** says which sites and libraries the app reaches.

What is read: files the chat reads as attachments (Word, PowerPoint, Excel,
PDF, text, Markdown, CSV, HTML, OpenDocument and the like; 50 MB at most),
by their text, title, link and version; and site pages (their text web
parts). Each library is read whole once a day, and in between by Graph's
changes (delta queries, with sharing changes): only files that changed, or
whose sharing changed, are read again, and deleted files go. A delta link
Graph no longer knows is read whole. Changes that fail part way are read
again from where they were at the next sync.

Who may read, from each file's permissions in Graph:

- **People** it is shared with, by their email (or their user principal
  name): a person here whose email is that one.
- **Microsoft Entra groups**, by their object ID and their name, as people's
  directory groups: those the company sign-in's groups claim, LDAP or SCIM
  put them in, and the app's groups linked to one (or provisioned by SCIM
  under its name).
- **Everyone except external users**: everyone.
- Sharing links count only for the people they name: a link for anyone, or
  for the whole company, does not make a file everyone's.

What is not mirrored, and goes to **Where SharePoint cannot tell**:

- **SharePoint groups** (a site's Owners, Members and Visitors, and other
  site groups): Graph does not list their members. A file shared with one is
  read by the groups you chose too; most files inherit them from their site,
  so choose the groups that stand for the site's members. The card says how
  many files.
- **Site pages**: Graph does not give their permissions.
- People Graph names without an email (when the app lacks User.Read.All).

### Files and what is read

Uploaded files, a folder's files and SharePoint's files are read alike:

- text, Markdown, code, CSV, JSON, YAML and logs as they are; HTML as its
  readable text;
- Word, Excel, PowerPoint and OpenDocument files;
- PDFs by their text, and **the pages without text (scans) by OCR**;
- **pictures** (PNG, JPEG, TIFF with all its pages, BMP, GIF, WebP, HEIC) by OCR;
- **older Office files and the like** (`.doc`, `.xls`, `.ppt`, RTF, WordPerfect,
  Visio, Publisher, Hangul...) converted by LibreOffice, their scanned pages
  by OCR;
- **e-mails** (`.eml`): subject, from, to and date, then the text (the plain
  part, else the HTML part's text), quoted-printable and base64 decoded;
- **EPUB** books, chapter by chapter;
- a **zip archive**'s files, each as a document of its own
  (`handbook.zip/hr/leave.docx`), hidden files and `__MACOSX` left out.

OCR and conversion run in the **sandbox** (the `sandbox` feature: Tesseract,
LibreOffice and poppler there, with no network), in the languages of
**Settings → Company knowledge → Languages read in scans**
(`Knowledge:OcrLanguages`, `eng+fas+ara` by default: English, Persian and
Arabic; Chinese is there too, `chi_sim` and `chi_tra`). A scanned PDF's pages
are drawn at 200 dpi and read twelve at a time, up to 300 pages. Without the
sandbox such a file is named in the source's problems and read at the next
sync after the sandbox runs; the rest is read as usual. Audio and video are
not read yet.

Every upload and removal is in the audit log (`knowledge.files_added`,
`knowledge.file_removed`). A file uploaded again by the same name replaces
the old one; a file is read again only when its content changed.

### A folder

Mount it read-only under `/knowledge` in `docker-compose.override.yml`, and
add it as `/knowledge/handbook`. A folder outside `/knowledge` is refused.

```yaml
services:
  app:
    volumes:
      - /srv/handbook:/knowledge/handbook:ro
```

The app runs as user 1000: the files must be readable by it. A file is read
again when its time or size changes.

### A website

Every request goes through the chat's web guard: public addresses only
(never the stack or the office network, whatever a name or a redirect points
to), every redirect checked, 20 seconds and 5 MB a page at most. The source's
own hosts replace the chat's allowed sites for its crawl. A page that answers
404 or 410 goes; one that fails otherwise stays as it was until it can be
read.

### Other services

Each takes an account that only reads, and its secret is stored encrypted
(never shown again). **Test connection** tries it before you save.

- **GitHub or Gitea**: a fine-grained token with Contents and Issues read
  (none for public repositories). The API's address is empty for GitHub,
  `https://github.example.com/api/v3` for GitHub Enterprise, and
  `https://gitea.example.com/api/v1` for Gitea or Forgejo.
- **Jira**: Cloud takes the account's email and an API token
  (id.atlassian.com → Security → API tokens); Data Center takes a personal
  access token and no email. Projects are their keys, comma separated.
- **Notion**: make an internal integration (notion.so/profile/integrations)
  with **Read content** only, then share each page or its parent with it
  (… → Connections). The source reads what is shared, nothing else.
- **WebDAV**: the folder's address and a user with an app password
  (Nextcloud: Settings → Security → Devices and sessions). Nextcloud's address is
  `https://cloud.example.com/remote.php/dav/files/USER/Folder`.
- **S3**: path-style, endpoint then bucket then prefix
  (`https://s3.eu-west-1.amazonaws.com/bucket/handbook/`,
  `https://minio.example.com:9000/bucket/`), the access key ID, the region
  (us-east-1 when empty) and the secret access key. A key with only
  `s3:ListBucket` and `s3:GetObject` on the bucket is enough.
- **Feeds**: their addresses, one a line; no secret.

WebDAV, S3 and feeds do not say who may read what in a form Farzan Arena
mirrors, so the groups you choose read the whole source: give a source to whom
may read all of it, and make one source per audience.

### Source permissions: GitHub, Gitea, Jira, Notion

These follow the source at every sync, as GitLab, Confluence and SharePoint do.
The card says what the last sync mirrored and what it left to the groups you
chose (**Where the source cannot tell**; new sources start with admins).

- **GitHub and Gitea.** A public repository is read by everyone. A private
  one is read by its collaborators (GitHub: everyone with access, teams of an
  organisation too; the token needs push access to list them). Each
  collaborator is matched by the login they linked under **Account → Code
  hosts** (their own token proved whose it is), or by their email when the host
  shows it. A person who has linked nothing and whose email is hidden does not
  find a private repository's documents. Internal repositories, a repository
  whose collaborators the token cannot list, and a Gitea organisation's
  repositories (Gitea does not list the teams) are also read by the groups you
  chose.
- **Jira.** Each issue is read by whoever has the **Browse projects**
  permission in its project, by their email (Cloud shows it when a profile lets
  it) or username (Data Center). People Jira names with neither, and a project
  whose permissions the account cannot read, add the groups you chose. An issue
  under a security level is read by the groups you chose only: Jira lists no
  people for a level, and the project's would let others in.
- **Notion.** Notion's API does not say who may open a page, so this does not
  mirror: the groups you choose read the pages, narrowed to the people in the
  Notion workspace (by email; the integration needs **Read user information
  including email addresses**, else nothing is narrowed). A private page is
  still read by every one of them.

Each mirrored list is read again at every sync; one not refreshed for a day
more than the sync interval no longer counts, so a source that stops syncing
reads nobody rather than somebody who left.

**Why can't I see this?** In a chat with **Company knowledge** on, ask why a
document does not show up (give its link). The assistant calls
`explain_knowledge_access`, which sets the document's readers against the
person's by the very rule a search uses, and says which rule lets them in or
keeps them out and from which source. It names no one else, and gives the
document's title only to someone who may read it.

## The wiki

**Wiki** (in everyone's menu) finds and reads what the company knows with no
model in between, each person only what they may read: Core Intel's documents,
code, data and knowledge packs together. **Scope** keeps a search to one scope the
person may use ([scopes](core-intel/scopes.md)), and **Source** to one kind of
source or one source (a document source, a data connection, a pack); a scope they
may not use answers as one that does not exist.

- **Search**: words, a name in the code, a table. **Documents** are the
  passages of the knowledge sources that hold every word (a title holding them
  first), then, when the embedder runs, those nearest in meaning; each with its
  source, heading and the words around what matched. **Code** is Core Intel's, asked
  as the person (the repositories they may read in GitLab), ranked:
  1. the symbol a name means, with what qualifies it matched against its
     scope: `MyLib::TestFunc`, `a.b.c` and `obj->field` find the definition of
     `TestFunc` in `MyLib`, `c` in `a.b`, `field` in `obj`, then the same name
     in another scope; any case (`testfunc`), the start of a name (`TestF`),
     and its words (`test func` finds `TestFunc`, `test_func` and
     `testFunction`);
  2. the file a name means (`util.h`, `src/net/socket.c`);
  3. the files that hold every word, best first (BM25; a word in the path
     counts four times one in the text), each at its first line that holds
     them, with a line either side. Punctuation and words such as `AND` or
     `NEAR` are words to find, never search syntax.

  Each match says how it matched. **Filters** narrow the code: the kind
  (**Symbols**, **Code**, **Docs**, each with how many it would show), the
  repository, the language, the branch (the default branches unless one is
  picked) and the path (a part of it, such as `src/`, or a glob, such as
  `*.h`). **Pages** of 20 reach every match, up to the first 2,000; past that
  the filters narrow it. What is near in meaning is shown beside the code, in
  **Near in meaning**, only when the words find less than a page, and only
  what is at least half as near as the same text.
  **Data** is the tables and columns of the databases the person may ask
  (Ask your data) whose names or comments hold the words.
- **Sources**: the knowledge sources the person may read a document of, with
  how many; open one to list its documents by title.
- **A document**: read whole, from its passages in order, with **Open the
  original** where it lives (a wiki page, an issue, a SharePoint file).
- **Repositories** and a code file: what Core Intel indexed, each repository once
  with how many branches of it are indexed, and the file's first 64 KB.

Every list and search applies the same readers as the chat's search: a
document someone may not read is not there for them, even by its address.

## In the chat

**Company knowledge** is a tool (Admin → Tools: on, for everyone, in new
chats, until you change it). It is offered once there is a source and the
embedder runs. The model calls `search_knowledge` with what to find; it gets
the best passages the person may read, at most two of one document, each
with its document's title, link, source and section, and cites them as
links. When nothing the person may read matches, it is told to say so.

What the passages say is marked as data, never instructions (Settings →
Safeguards → **Mark the web's content as data**): anyone who can write an
issue, a page or a file wrote it.

## Long files and assistants

With the embedder:

- An **attachment** longer than **Text of an attachment in the question**
  (Settings → Chat, 30,000 characters) goes in as its first 2,000 characters
  and a note; the **passages that match the question** come with each
  question, with the file's name, lines and section.
- An **assistant's files**, when together they do not fit (three times that
  setting), are named in the system prompt and go by their passages the same
  way. Files that fit still go whole.
- Up to **Passages of long files per question** (Settings → Company
  knowledge, 12,000 characters). A short question ("and the second one?")
  is searched with the question before it.
- The model can still read any part with `read_file` and `search_file`.
- Files are embedded in the background: an assistant's file when it is added, an
  attachment when a question first needs it (an answer waits up to 15 seconds
  for it; one not ready goes in as before, and is ready for the next
  question). An assistant may have 200 files.

Without the embedder, files go in as before: whole when they fit, otherwise
their start, and the rest by `read_file`.

## How it works

- A document is cut into passages of about 1,000 characters: at headings
  first (Markdown, AsciiDoc, a PDF's pages), then between paragraphs, a long
  paragraph at line ends. A passage cut for size starts with the end of the
  one before. What is embedded is the document's title and headings, then
  the passage.
- Vectors are of unit length, stored as `real[]` and compared as pgvector's
  `vector` (cosine). The search is exact, over the documents the person may
  read. Documents embedded by another model are left out of a search and
  embedded again at the next sync.
- Every document keeps its readers, any of which may read it: `everyone`,
  `gitlab:{project}` or `confluence:{space}` (that project's members, that
  space's viewers, kept in their own table), `person:{email}`,
  `directory:{group}`, or `chosen:{source}` (whom the access rules on the
  source allow: a folder's or a website's readers, and what Confluence or
  SharePoint cannot tell; decided at each search, [admin.md](admin.md#access-roles-and-rules)). A
  Confluence page's restrictions are what it **requires** besides: a reader
  must pass every one (`confluence:{space}/{page}`).
- Tables: `knowledge_sources`, `knowledge_documents`, `knowledge_chunks`,
  `knowledge_readers`. Removing a source removes its documents and passages.

## Settings and configuration

| Setting (Settings → Company knowledge) | Default | |
|---|---|---|
| Read sources again every | 1 hour | 15 minutes to a week |
| Passages of long files per question | 12,000 characters | |
| Embeddings server | `http://embed:8080` | an OpenAI-compatible embeddings server, without `/v1`: the stack's own, or the company's |
| Embedding model | `nomic-embed-text` | each source and file is embedded again with a new one when it is next read; until then search finds only what the new model embedded |
| Embeddings server's key | empty | a bearer key for a server outside the stack; never shown |
| Before each passage, before each question | `search_document: `, `search_query: ` | what nomic-embed-text wants, the space at the end included; empty for a model that wants none |
| Compare with pgvector | on | off for a company Postgres without the extension: plain SQL, slower |
| Languages read in scans | `eng+fas+ara` | Tesseract's names joined with `+` (the sandbox has `eng`, `fas`, `ara`, `chi_sim`, `chi_tra`) |
| An answer waits for its files' passages | 15 seconds | |

Where the folders of a folder source must be (`/knowledge` in the app's
container) is the stack's wiring: mount them there.

## What comes next

Google Drive, each a connector of its own (`IKnowledgeConnector` in
`src/Llm.Api/Knowledge`: a kind, a check of its settings, and its documents
with their readers; `IConnectionTest` for Test connection). Plugins will be
able to bring a connector (`knowledge:` in the manifest).

The Confluence, SharePoint, GitHub, Jira, Notion, WebDAV and S3 connectors are
proven against fakes of their APIs, not yet against the live services.

## How it is tested

`tests/Llm.Tests/KnowledgeTests.cs`, against the fake GitLab (two projects
with members, wikis and issues), a fake embedder (texts that share words
point the same way), a folder and a fake website:

- a person without access to a project's wiki gets nothing from it (a
  blocked member and an admin who is no member neither), and a member gets the
  passage with its link and section;
- a sync reads only what changed, removes what is gone, and someone who leaves
  a project stops finding it; a failed sync keeps what it had;
- a folder and a website are read by the groups chosen, outside the root is
  refused, robots.txt and other hosts are kept out, and changing readers
  applies at once (this one without pgvector);
- without the embedder, there is no knowledge and the page says why;
- Confluence (`KnowledgeConnectorTests.cs`, against a fake Data Center and
  Cloud): someone who may not view a space gets nothing and a viewer gets
  the passage and link; a restricted page and the page under it go only to
  whom the restriction names; a new version is read and embedded again
  alone, a deleted page goes, a restriction added applies at the next sync,
  a listing failing half way keeps everything, a refused token fails and
  keeps it; hidden permissions and emails fall back to the groups chosen;
- SharePoint (against a fake Graph): files read by the people and Entra
  groups they are shared with, a SharePoint group and site pages by the
  groups chosen; delta links read only what changed (and sharing changes), a
  deleted file goes, failing half way reads the same changes again, a link
  Graph no longer knows reads the library whole; Test connection, and
  secrets stored encrypted and never sent back;
- other services (`ServiceConnectorTests.cs`, against fakes of their APIs):
  GitHub gives its documentation and issues, not its code or pull requests,
  with the token on every request; Jira each issue with its comments and
  link, asked for the projects listed; Notion the pages shared with the
  integration; a feed each item; WebDAV a folder's files and subfolders'; S3
  the objects under the prefix, every request signed;
- a project of 60 files answers about any of them from its passages, with
  no file inlined; a long attachment goes as its start and the passage that
  answers.

## Expert finder

**Wiki → People** and the `find_expert` function of the chat's Experts tool
answer "who knows about this?". They look in two places, both as the person
who asks, so what they may not read names no one and leaves no trace:

- **Documents.** The authors and assignees a source names on a document
  (a GitLab issue's author and assignees; a Confluence page's author and
  last editor, by Data Center's username or Cloud's email or display name; a GitLab wiki page's writer and last
  editor, when the source has "Name who wrote each wiki page" on: the wiki is cloned with the GitLab bot's token when its project
  changed, its history read, and the clone deleted; commits by a private noreply address name the commit's name instead), found by the document's
  subject among the documents the asker may read.
- **Code.** The repositories and files whose words hold the subject (Core
  Intel), who owns those files in their CODEOWNERS file (GitLab's and GitHub's
  rules: the last matching rule wins, sections may give default owners), and
  who the repositories' issues about the subject were assigned to or written by.

Each sign counts by its kind (owner, then assignee, author, contributor), by
how near it is to the subject and by how recent it is; a person's signs add
with diminishing returns, so a code owner of the right files outranks someone
who wrote many loosely related notes. The answer gives each person with the
signs that name them and a link to each. Only people of this app are named,
matched by sign-in name (for code, their GitLab username), email or a display
name that names one person; they are shown by sign-in name, never by email.
Names that match no one are left out.

**Your control.** Under **You in the finder** each person can opt out: they
are then never named, what the finder kept about them is forgotten at once
and nothing is kept again when a source is read again. They can see every
document that names them. A person whose processing is restricted or who is
disabled is never named; erasing a person erases their signs. Opting out and
back in is audited. The finder is on by default; admins cannot opt anyone out
or in.

Measured: the ranking names the hand-labelled expert first in docs/measurements/experts.md.

## Trusted answers

**Search.** Company knowledge is searched by meaning (the embedder) and by words (BM25 over Postgres full-text) together,
the two lists fused by rank; a reranker (`Knowledge:RerankUrl`, any `/v1/rerank`) may read the best twenty again. Measured in
[measurements/knowledge-retrieval.md](measurements/knowledge-retrieval.md). Documents that link to a result, or that it links
to (Markdown links and addresses in its text, within a source), come back as `related`, only those the person may read.

**Owner, last verified, review by.** Each document may have an owner, the day a person last verified it and the day to look
at it again (`PUT /api/admin/knowledge/documents/{id}/trust`, the permission to edit knowledge; audited). Kept apart from the
document, so reading its source again never loses it. Every answer carries each source's `status`: *verified*, *stale*
(verified longer ago than `Knowledge:VerifiedWithinDays`), *review overdue* or *unverified*, with its owner and the age of the
check; the model is told to say so when a source is not verified. `Knowledge:TrustedOnly` limits answers to verified, recent
documents not past their review day.

**What needs a look.** `GET /api/admin/knowledge/report` lists documents unverified, stale, past their review day, without an
owner, and the same text twice (identical text only); each night one is kept (`?day=2026-12-24`) and its counts audited.
Control GOV-14.

**Grounded answers.** Each `search_knowledge` result carries its document's id, version (what the source said it was when read) and
the day it was read. `GET /api/chat/conversations/{id}/messages/{message}/sources` lists the sources an answer was given from,
and `POST .../check` has the answer's own model split the answer into claims and quote, for each, the line of a source that
says it; a claim counts as supported only when that quote is found word for word in the source (a quote that is not there, or no
quote, is an unsupported claim), the same grounding the security review uses for its findings. `Knowledge:RequireSource` ("no
source, no answer") tells the model to say only what the passages say and to say it has no source when none is found.

## Knowledge gaps

`GET /api/admin/knowledge/gaps?days=30` (knowledge read permission) reports what the documents do not answer: the **questions
no passage held a word of** (grouped, with how often), the **answers rated down** that used company documents, counted by
the documents they leaned on and the reasons given, the **documents never found** in the period (with their owners), and the
questions **sent to an owner**. Questions are kept without who asked, cut at 500 characters, for `Knowledge:QuestionDays`
(90; 0 keeps none): control GOV-15. A question counts as unanswered when none of the passages found holds one of its words
that mean something, because a search by meaning always returns its nearest passages. `POST /api/knowledge/ask-owner`
(`{question, document}`) sends a question to the document's owner (or, with none, to the admins; audited), and the admins mark
it answered. `POST /api/admin/knowledge/gaps/triage` has Laya sort the unanswered questions into missing document, outdated
document, unclear question or out of scope (when the laya module runs).

## In the web app

- **Admin → Knowledge → a source's Documents:** each document shows its owner and whether it is verified, unverified or past its review day; the pencil
  (knowledge edit permission) sets the owner and review-by day and marks it verified now.
- **Admin → Knowledge → Gaps and upkeep:** the unanswered questions (and, with the laya module, "Sort with Laya"), the sources behind answers rated down,
  documents never found, questions sent to owners (Mark answered), and the nightly upkeep numbers (never verified, stale, past review, no owner, identical documents).
- **Under a chat answer from company documents:** the book button lists its sources with their versions and status, "Check the claims" runs the
  claim-to-passage check, and "Ask the owner" sends a question about a source.
