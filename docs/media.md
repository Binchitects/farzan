# Media

Pictures from a few words; a picture changed by saying how, all of it or only the
part painted over; variations of it; the picture four times as large, or cut out of
its background; a short clip that starts from it; vector drawings (SVG) that move;
speech in a voice from a sample, and music. **Workspace → Media** (`/media`).

## Media

The front page has a card for each module, and every Media page has the same bar at its top:
**Picture, Vector, Video, Speech, Music, 3D, Media Builder Graph**, and apart from them the
**Gallery**. A module's page has its controls on the left and what it made on the right. Choices
used now and then are under **Fine-tune**.

| Module | What you can set |
|---|---|
| Picture | Style, shape (six), how many; light, view, detail (draft, normal, fine), seed, what to leave out (with a picture model that takes it) |
| Vector | Illustration, diagram or drawn SVG; style or tracing, shape, moving or still; colours, kind of motion |
| Video | A narrated story (shots, tone, narration language), or a clip from one of your pictures: camera, length, detail, seed, what to leave out |
| Speech | Its own voice or one from a sample, how lively; pace, how much takes differ |
| Music | Style words, length up to four minutes, lyrics with their sections; tempo, quality, seed |
| 3D | Look, which model; how many faces, seed |

**Describe a picture** and press **Make it**. **Upload a picture** brings one of yours in to work on.

Each piece of work runs in the background, in its turn on the GPU: the results
show it where it will be, with what it is doing (waiting for the GPU, loading the
model, drawing). You may have three going at once. Work that takes more than a
minute says in the bell when it is done, so you can leave the page.

Open a picture, from a module's results or the gallery, to work on it. A click on the picture there (or a clip,
a sound's sign, a 3D model) shows it large, with the rest of the gallery an arrow away; **View it large** does so
for a drawing.

- **Change**: say what changes ("give the fox a blue knitted hat"). It changes the
  whole picture as you say, keeping the rest of it. **Paint the part** to change
  only what you paint over: the picture model redraws it and the rest stays exactly
  as it was, the edge of the painted part blended softly. **Erase**, **Undo** and
  the brush's size help paint it.
- **Variations**: one, two or four pictures like it, **a little**, **some** or **a
  lot** different.
- **Enlarge**: four times as large, its details drawn in (Real-ESRGAN), up to 8,192
  pixels a side.
- **Move**: a clip of two to five seconds from the video model that starts from the
  picture; say what happens. It takes a few minutes.
- **Cut out**: the background taken away (BiRefNet), a PNG whose background is
  see-through, to put on slides, pages or other pictures.

**Made from** opens the picture it came from. **Download** saves the file; **Delete**
takes it out of the studio with its file (an upload stays in your files).

## Vector drawings

**Vector** makes an SVG: sharp at any size, small, and made of parts that can move.

- **Illustration** (with the picture model): the picture model draws it flat, and it
  is traced into clean vector shapes (vtracer). Its things are found and named as
  parts: the chat model names the things in your words (a fox, the moon, stars), a
  small model on the studio server finds where each is in the picture (CLIPSeg),
  and the shapes are grouped into them. Many of a kind (stars, birds) become a part
  whose pieces can move one after another. **Traced as** sets how closely it
  follows the picture: an illustration, more detail, an icon, a logo.
- **Drawn as SVG**: the model writes the SVG itself in a style (flat, line,
  isometric, gradient, icon, cute, geometric) and a shape. Best for icons, diagrams
  and simple shapes; what it got wrong (not XML, parts off the canvas, no names)
  goes back to it to fix, and a model that sees looks at its own drawing.
- **An SVG** of your own: it is made safe on the way in (no script, no outside
  references, nothing that is not drawn), and you are told what was taken out.
- A picture of yours: open it and choose **Vector** to trace it.

Open a drawing to work on it. Its stage plays its motions: pause, scrub the time,
or play it again and again.

- **Animate**: say what moves and how ("the stars twinkle one after another, the
  moon glows, the fox breathes"); the model plans the motions from its parts. Or
  **Pick a part** on the stage, **Give it a motion**, and set each motion by hand:
  what moves, how (fade, slide, pop, grow, spin, orbit, float, drift, bounce, sway,
  swing, wave, pulse, breathe, twinkle, glow, heartbeat, wiggle, shake, blink, draw
  the lines on, a colour change, or keyframes of your own), how long, when, once or
  in a loop. **Play these** keeps them. Motions are written into the SVG as CSS, so
  the file plays them anywhere: in a page, a slide, an `<img>`.
- **Change**: say what changes, or change **Its code** by hand: the stage shows it
  as you type, and **Use this code** keeps it.
- **Export**: a **PNG** (up to 4,096 pixels), a looping **GIF**, an **MP4** on a
  colour, a **WebM** that keeps its see-through background, or a **Sprite sheet**
  (every frame in one PNG, for games and pages). Moving ones are recorded by the
  stack's own Chromium (the **browser** module), frame by frame. Each goes into the
  gallery beside the drawing; **SVG** downloads the drawing itself.
- **Versions**: every change is kept (the last 50); **Put back** brings one back as
  a new version.

In a chat, the **Vector drawings** tool draws and animates SVG the same way
(`draw_svg`, `animate_svg`); each is shown in the chat as it plays and kept in the
studio, to change and export there.

## Videos

**Video** (with the picture and video models) makes a short narrated video:

1. Say what the video is about, and how many shots (3, 5 or 8). The model writes a
   storyboard: a title, and for each shot what is seen (in English, for the video
   model) and what the narrator says over it (in the language you wrote in).
2. Read and change it: each shot's words and length (2 to 5 seconds), shots added
   or taken out, the title, **the narrator** (your voice settings, Account → Voice,
   or a voice from a sample you may use), and **music under it** in words.
3. **Make the video**. Each shot is drawn by the picture model, then set moving from
   that picture by the video model (a few minutes a shot); the narration is spoken;
   the music is made for its length; then it is cut into one MP4 (1280 × 720): each
   shot as long as its clip or what is said over it, captions from the narration,
   the music quieter while the narrator speaks. The bell says when it is ready.

What was made is kept with the storyboard: a changed shot is made again alone (its
picture and clip when what is seen changes, its narration when what is said
changes), and **Make again** on a shot draws it anew. The video is in the gallery;
deleting the storyboard keeps it there.

## Speech and music

With the **studio** module, the card at the top also makes:

- **Speech**: words spoken (up to 3,000 characters), in the voice model's own voice
  or in **a voice from a sample**: record 10 to 30 seconds, or give a sound file.
  A sample's voice is used only when you tick that the voice is yours or that its
  owner lets you use it; what it says carries the model maker's inaudible
  watermark (Chatterbox's Perth), so it can be told apart as made by a model. **How
  lively** sets how much feeling it speaks with.
- **Music**: from a description (style, instruments, mood, tempo) and lyrics, or
  none for instrumental music; 15 seconds to 2 minutes (ACE-Step). Mark the lyrics'
  parts with `[verse]`, `[chorus]` and `[bridge]`.

Each comes as an MP3 in the gallery, under **Sound**.

<a id="node-studio"></a>

## Media Builder Graph

**Media → Media Builder Graph** is a canvas for work with more than one step. Start an empty graph, or
have the **graph maker** build one from a sentence (your chat model picks the nodes and
links them; only a graph that passes the same checks as a hand-made one is kept), or start from one of
20 **templates** (pictures, changing a picture, design, video and sound, 3D). A graph is made of **nodes**, each with dots to join: what a node makes leaves
by a dot on its right and goes into a dot on the left of the next. A dot has a type (colours on the
canvas): **words**, **picture**, **video**, **sound**, **drawing**, **3D model** or **LoRA**; only the
same type joins (a result and a join point take any), one line goes into a dot, and lines that go round in a circle are refused.

Where the graph maker's model leaves something out, it is filled only where one thing can go: a step
without words takes what you typed, and an input left unlinked takes the one node that can feed it.

| Group | Nodes |
|---|---|
| Inputs | Words; a picture, clip, sound, drawing or 3D model from your gallery |
| Words | Join, fill a template, find and replace, pick one line, add a style, ask the chat model, describe a picture (needs a chat model that sees) |
| Picture | Make, edit (up to three pictures), make it different, change a part, extend, add a LoRA, enlarge, cut out |
| Picture tools | Resize, crop, rotate, mirror, adjust, filter, blend, lay one on another, grid, put on a background, add a border, write on it, match colours, mix by a mask |
| Masks | Paint by hand, find by words, a shape, from what is clear, from what is bright; grow, soften or turn round; join two; cut out by a mask |
| Drawing | Draw, trace a picture, animate |
| Video, sound, 3D | Set a picture moving; speak words, make music (with lyrics); make a 3D model |
| Flow | Take one of several, join point, compare two (a slider), group, note, result |

Picture tools are worked by the studio server without a model (the **studio** module). Make, edit,
make it different and set moving take a **seed**: the same seed and words make the same again.

**More settings**, folded in the panel, are the ones a picture maker's other tools show: which
**model**, what to **leave out**, **steps**, **guidance (CFG)**, **sampler**, **scheduler**, and a
**second, larger pass** (draw, make larger, draw over for finer detail) with its strength. Left empty,
each is the model's own. Enlarge can use another **upscaler** of the library.

**LoRAs** are small additions to a picture or video model: a style, a character. An administrator
downloads them (Admin → Models → Find on Hugging Face → LoRAs) or puts them in `image/loras/`; then
**Add a LoRA** chooses one and how strongly, several one after another. A LoRA fits only the model it
was made for.

**Masks.** White is the part to change. **Change a part** draws again only what the mask marks, as your
words say, with the picture as the model's reference: it needs a model that edits (such as FLUX.2-klein).
**Extend a picture** draws what is beyond its edges: say all that is in the larger picture, or leave the
words empty for those it was made with. Both keep every pixel outside the mask as it was. Where the new
part meets the old depends on the model: try another seed.

**Editing.** Drag from the list, or **double-click** the canvas (or **Space**) and type a node's name;
let go of a line on the empty canvas to add a node that takes it. A node's settings are on the node
and in the panel on the right, where it can be renamed. **Shift+drag** selects a box; **Ctrl+C** and
**Ctrl+V** copy and paste, **Ctrl+D** duplicates, **Ctrl+B** switches a node off (what it takes goes
straight on), **Ctrl+Z** and **Ctrl+Y** undo and redo, **F** shows everything; a right click has the
rest. **Move a link** by dragging its input end; drag back from an input to find a node that feeds it;
**drop a node on a link** to put it in between, or take it out of its lines from its menu. Nodes snap
into line with each other. **Ctrl+G** puts a named, coloured **group** around the selected nodes, moved
as one. Nodes fold to their title and take a colour. A file dropped on the canvas becomes a gallery
node. **Export** and **import** carry a graph as a JSON file. The graph is saved a moment after each
change, and at once when you leave the page or press **Ctrl+S**.

In the gallery, open an item and choose **Open in Media Builder Graph** to start a graph from it.

**Several in a row.** *How many times* (up to 20) runs the graph again and again, each with new seeds but
for those you set. **Earlier runs** shows what the last runs made, and **Bring its graph back** returns
the graph as it was for one.

**Run** makes the nodes one after another, in the order their lines give. Each node that makes media
is one ordinary media job: your limits, safeguards, credit, the GPU's turn and the request log apply
as in the other pages (when you have other work going at the limit, the run waits its turn). **Run up
to here** runs a node with the nodes it takes from. A node whose settings and inputs are as they were
when it last made something **keeps** what it made (shown as *kept*), as long as the item is still in
your gallery; change the words of the first node and only what follows is made again. **Run all again**
ignores what was kept. **Stop** stops after the node being made; run again to go on from there. A node
that cannot run (nothing joined to a dot it needs, a model you may not use) fails the run and is named;
what follows from it is not made, and everything that does not need it is. Everything made comes into your gallery. A run costs what its jobs cost;
the panel says about how long it takes and how much GPU memory the biggest node holds (one node at a time).

A graph is checked when it is saved (kinds, dots, types, circles; at most 150 nodes and 400 lines).
API: `GET/POST /api/media/graphs`, `POST /api/media/graphs/make` (`words`), `GET/PUT/DELETE /api/media/graphs/{id}`,
`POST /api/media/graphs/{id}/runs` (`node`, `fresh`), `GET .../runs/{run}` and `POST .../runs/{run}/stop`,
`GET /api/media/graphs/nodes` (the kinds, with their dots, settings, time and GPU memory).

Not yet: grouping nodes into one reusable node, a clip from a storyboard, sharing graphs between
people, runs from API keys, as an automation step or from a plugin, and
importing other tools' workflow files.

## 3D models

With the **studio** module and the **Make 3D models** permission (an admin can take it away under Access),
**3D** makes a model
of one thing (in a chat too, with the **3D models** tool): from a few words
(the picture model draws it first, on its own), or from a picture (open it and
choose **3D**; its background is taken away first).

The models are a **library** (Admin → Models → 3D models), not fixed: each is an
engine of the studio server and a folder of its files in the model library. Two
come with the stack, and more can be added:

- **TripoSG** (`triposg`, 8 GB to download), the default: the shape in detail,
  without colour. About 6.5 GB of GPU memory, and about three minutes on an RTX 3090.
- **TripoSR** (`triposr`, 1.7 GB): coarser, with the picture's colours. About
  3.5 GB, and about 12 seconds.

Where several are ready, the 3D tab shows each with its colour and its time, and
the chat's tool takes a `model` (its name); left out, the default one makes it.
The model turns on the page; **GLB** downloads it, and **STL 50, 100 or 200 mm**
gives a file to 3D print, its longest side that long, standing on the plate. A
picture of one object, seen whole and a little from the side, works best; what the
picture does not show is guessed.

### Refining a 3D model

A **refiner** makes a finer model of one already made: sharper edges and surfaces,
as a picture of the thing shows them. The engine for it is DetailGen3D
(`detailgen3d`, 3.7 GB to download, MIT). It is not one of the default models:
an admin downloads it under **Find on Hugging Face** → **Refine and texture 3D**
and adds it as any 3D model.

With one there, a 3D model opened in the gallery has **Refine its shape**, and the
Media Builder Graph has the node **Refine a 3D model**. It goes by the picture the
model was made of (for one refined before, the picture the first was made of), or
by another you choose: the same thing, seen whole from its front. It does most for a
coarse model, as TripoSR makes: clean panels, joints and hands where there were lumps.
One of TripoSG's is detailed already: some parts come out finer, and others, a face
above all, may come out different. A model made
from words keeps only the small picture it is shown with, and is refined from that.
The new model is kept beside the first, in the same place and size and with its
colours. The picture decides the detail, not the shape: one of something else is
not refused, and gives this shape details in that thing's style. It costs the refiner's price, as a 3D model does.

A refiner is never the default that makes models, and is not offered to API keys.

### Adding and testing a model (Admin → Models → 3D models)

**Find on Hugging Face** → **Make 3D** searches the models that make 3D from a
picture, says which the studio has an engine for, and downloads one with every
file it needs into its own folder; **Add as a 3D model** under Downloads fills the
form below in. **Refine and texture 3D** finds refiners the same way: DetailGen3D
runs here; another refiner, or one that paints a model, can only be kept in the
library.

**Add a 3D model** takes a name (what the chat, the studio and `/v1/models` call
it), the **engine** (what the studio's image has code for: `triposr`, `triposg`,
`detailgen3d`),
its **folder** in the model library (under `studio/`; the engine's files must be
in it, and the list says which are not), and, if wanted, the GPU memory and time
(else its engine's usual), its **price a model** (else Settings → Prices) and a
note. **Test** makes a small model (5,000 faces) from a test picture with the
real files, the studio server and the GPU turn a real job has: the chat model
leaves the GPU for it, and the card then says how long it took and how many faces
came out, or why not. **Make default** says which one is used when none is named
(the studio's page, the chat's tool and `/v1/3d/generations`). Removing a model
leaves its files in the library; models already made keep their name.

The studio server loads the model asked for (one at a time; another is unloaded
first), and gives the GPU back when it is unused for a while or a chat model needs
the room. Priced per model: its own price, else Settings → Prices. Each is listed
in `/v1/models` with its price, and offered to API keys at `/v1/3d/generations`
(`model` names one; left out, the default).

## What it needs

- The **imagegen** module and a picture model (Admin → Models); FLUX.2-klein is the
  default. Enlarge needs its upscaler, `image/upscale/RealESRGAN_x4plus.safetensors`
  in the model library: it is downloaded with the picture model's files
  (Comfy-Org/Real-ESRGAN_repackaged, 67 MB), and the picture server reads it from
  then on.
- For **Move**, the **videogen** module, a video model and the **Video** permission.
- For vector drawings, the sandbox (tracing, PNGs and videos) and the **browser**
  module (recording moving ones). Their parts are found with the **studio** module's
  CLIPSeg (CIDAS/clipseg-rd64-refined, 603 MB, on its CPU), fetched with its other
  models; without it a traced drawing's parts are its islands of shapes.
- For **Cut out**, **Speech** and **Music**, the **studio** module
  (the `studio` feature): one service on the GPU with BiRefNet lite (178 MB),
  Chatterbox's English model (3.2 GB) and ACE-Step v1 3.5B (8.3 GB), fetched into
  the model library's `studio` folder with the default models (Admin → Models).
  One of them works at a time; it is loaded when asked for and unloaded after three
  minutes unused, so the GPU goes back to the chat models. One that does not fit in
  the GPU's free memory says so. Speech and music need the **Speech** permission;
  speech is priced as text read aloud, music per minute (Settings → Prices).
- The **Pictures** permission opens the studio. Each picture counts toward the
  person's pictures a day (Safeguards) and their credit for pictures; a clip toward
  their credit for video. Their words go through the safeguards' rules first.

Pictures and clips are the person's files: they count toward their room (Storage),
and the storage page shows them as **In the media studio**. Their cost is booked in
the gateway's log as the chat's, at the model's price per picture (or per second of
video), so usage, credit and chargeback count them.
