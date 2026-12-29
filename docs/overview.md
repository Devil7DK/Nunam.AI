# How Nunam works

Nunam finds files on every computer in your home by what is in them: the words in a document, the text in a scanned bill, or what a photo shows. It runs on your own hardware, and nothing is sent to an outside service unless an admin adds a cloud model to describe images ([describing with other models](deployment.md#describing-with-other-models)).

## The parts

| Part | Runs on | What it does |
|---|---|---|
| **Indexer** | each computer with files (Windows, Linux) | Scans the folders you choose, watches them for changes, and reads each file locally: text from PDFs, Office files and plain text, OCR of images and scanned pages, tags of songs, details of videos and photos. Sends what it finds to the server. |
| **Database** | the server | Postgres with pgvector. Holds the extracted text, file details, a scaled-down preview of each image, and the vectors used for search by meaning. |
| **AI worker** | the server | Sends each preview to a vision model for a short description, then turns the text and description into a vector with an embedding model. Reads each image and video preview for search by picture, and, once turned on, finds the faces in it and groups them into people; both run on the server's own CPU. |
| **Ollama** | a machine with a GPU | Runs the two models. Any Ollama server on your network works, or an OpenAI-compatible one such as LM Studio. Describing can also go to a cloud model, which sees only the previews its settings and the safety check allow. |
| **API and web UI** | the server | Search, previews, accounts and sharing, and the *Machines* page to add machines and see each indexer's status, logs and settings. Indexers and the AI worker reach the database only through the API. |

## What leaves each computer

The indexer reads files where they are and never copies them. It sends the server only:

- the path, size, dates and type of each file;
- the text it could extract, capped at 500,000 characters per file;
- for images, scanned PDFs and videos, one preview image of at most 1568 pixels on its longest side;
- details such as page count, camera model, GPS position or song title.

Opening a result shows that preview and text. The file itself stays on its computer until someone plays or downloads it: then the indexer reads just the part asked for and sends it through the server to that browser, and the server keeps none of it. Video and audio in formats browsers play (MP4, WebM, MP3, M4A, Ogg, FLAC, WAV) play in the preview, PDFs open in the browser's own viewer, Word, Excel and PowerPoint files show their pages after *Load preview* (the server converts them to PDF with LibreOffice and keeps neither), and any file can be downloaded. Turn off *Play and download files from the UI* in a machine's settings (`Indexer:ServeFiles`) and its files are never read for anyone.

## Searching

A search runs two ways at once and merges the two rankings:

- **Keywords** match file names and the words inside documents, OCR text and AI descriptions, with highlighted snippets.
- **Meaning** compares the query's vector with each file's, so "when is the electricity bill due" finds a scanned bill, and "photo from a holiday" finds the photo, even when no word matches.
- **Looks** compares the words with what each image and video preview shows, so "a little child" finds photos of children with no description at all.

To search with a picture, drop it on the search box, paste it, or pick it with the button beside the box: images that look like it come first, and words and filters typed with it still apply. A file's preview has a *Similar images* button that does the same with that file.

Keywords or meaning can also be used alone, and results can be narrowed by type, machine, extension, date, AI description and image rating. Images rated explicit are left out unless *Explicit images* in the filters is set to Blur (shown blurred until clicked) or Show; it goes back to Hide every time Nunam is opened. If Ollama is unreachable, search falls back to keywords, and new files wait in the queue until it is back.

### Filters in the search box

Filters can be typed along with the words; the box shows each as a chip, and the **?** button lists them.

| Type | Finds |
|---|---|
| `path:/backups/phones/` | files whose path contains the text (`\` and `/` both work) |
| `path:*/WhatsApp/*.jpg` | path wildcard matching the whole path: `*` any characters, `?` one |
| `path:~IMG_20(19\|20)` | path regular expression (Postgres syntax, case-insensitive) |
| `name:IMG_*.jpg` | file name, in the same three forms |
| `rating:sensitive` | images rated `safe`, `sensitive`, `explicit`, or `unrated` |
| `type:image`, `ext:pdf,docx`, `machine:home-*` | type, extensions, machine name |
| `described:no`, `by:claude` | files with or without an AI description, or described by a model or provider |
| `modified:2024`, `modified:2024-03`, `modified:>2024-03-01`, `modified:2023..2024` | modified in a year, month or day, after or before one, or between two |
| `size:>10mb`, `size:1mb..5mb` | size, in b, kb, mb, gb or tb |
| `person:Amma`, `person:"Amma Appa"` | photos of someone named on the *People* page; `*` allowed |
| `like:<file id>` | images that look like that file, most alike first; set by *Similar images* and by searching with a picture |

A leading `-` excludes (`-path:/WhatsApp/`), and quotes keep spaces in a value (`path:"My Pictures"`). Different filters must all match; the same filter twice matches either value. Filters alone, without words, list the matching files newest first. `beach rating:safe path:/Pictures/ -path:/WhatsApp/` finds beach photos rated safe under Pictures, outside WhatsApp folders.

## People

With faces turned on (*AI* → *Faces*), the AI worker finds the faces in every image and video preview on its own CPU, using InsightFace's buffalo_l models, which the server's owner adds because their licence allows non-commercial use only. Faces that look alike are grouped into people once the same face turns up in three photos. The *People* page lists them: name someone, hide strangers, or give two people the same name to merge them. A file's preview shows its faces; pick one to find similar faces, see all photos of that person, or put the face in someone else.

Names are shared by everyone on the server, but each person sees only faces in files on machines they can search. *Delete all faces* on the AI page forgets every face and name.

## Asking

The **Ask** page takes a request in plain words, such as "where are my bills" or "find the land documents". A chat model turns it into searches, using the words such a file would contain and the search box's filters, tries other wording when the first search finds little, and shows the files that fit with a few words on why. Follow-ups such as "only the ones from 2023" refine the last answer. Every search runs as the person asking, so it finds only what they may see, and the model can only show files its searches returned.

When an admin allows it (*AI* → *Assistant* → *Let the Ask page's model read the text of files it finds*), the assistant also reads the text of the likeliest files and answers from them: "how much was my March electricity bill?" gets the amount and the due date, with the bill shown. Otherwise it finds files but answers only from what search results show.

Conversations are kept only for people who turn on *Keep my conversations* on the Ask page; otherwise a conversation is gone when the page is left. Saved ones can be deleted there.

## Other AI apps (MCP)

Nunam is also an MCP server, at `/api/mcp` on the web UI's address, so AI apps such as Claude Desktop, claude.ai, Claude Code, Open WebUI or LM Studio can search the files. There are two ways to connect one:

- **Sign in (OAuth).** Add the MCP address as a custom connector, as in Claude Desktop or claude.ai. The app opens Nunam's sign-in and a consent page that shows where the app returns to; *Allow* connects it. Connected apps are listed, and can be disconnected, under the account menu → *Access tokens and apps*.
- **Access token.** For apps that take a header instead, make a token in the same dialog and give it to the app as `Authorization: Bearer`; for Claude Code the dialog shows the `claude mcp add` command. The app then searches as that person, on the machines they may see, with these tools: `search_files`, `get_file`, `find_similar_images`, `list_machines`, `list_people`, and `read_file_text` while an admin allows MCP clients to read file text. Tokens and connected apps work for the MCP server only; deleting or disconnecting one stops it at once.

## Jobs

Each new or changed file goes through up to six stages: the indexer reads it, the safety check rates its preview, a vision model describes it, the embedding model turns its text into a vector, and the AI worker reads its preview for image search and for faces. The **Jobs** page shows each stage's queue, how many files it has done, its speed and the time left, for all machines or one, and the latest failures with their errors.

Each stage can be restarted from there: *Queue the rest* queues the files without its result, *Redo all* every file it applies to, *Retry failed* puts failed jobs back, and *Clear waiting* empties its queue. Reading files again is for admins and a machine's owners, on machines that allow remote management; the AI stages are for admins.

## Disk usage

The **Disk usage** page shows where the space goes, on all your machines together or on one, like WinDirStat: a treemap of the current folder, two levels deep and coloured by file type, beside a table of its folders and files by size, the space each file extension takes, and the largest files under it. Switch the treemap to *Files* to see the largest files on their own, wherever they are under the folder. Click a folder to go into it, or a file to preview it.

Sizes are added up from the index, so only files under a machine's watch folders count, and excluded folders don't. Nothing on the page deletes or moves files.

## Who sees what

Every person signs in with their own account. Admins see every machine. Everyone else sees only the machines shared with them, and the owner of a machine decides who that is. Each indexer signs in to the API with its own machine token, which reads and writes only its own machine's files. Removing a machine in the UI revokes its token.

## Getting started

1. [Deploy the server](deployment.md): Postgres, the API, the web UI and the AI worker in Docker.
2. [Add each computer](adding-a-machine.md): copy the install command from *Machines* → *Add machine*, run it there, and choose its folders.
