# AI Vision

AI Vision sends images from Hydrus to a vision-capable large language model and shows its answer — a description, a classification, whatever your prompt asks for — together with suggested tags you can edit and send to Hydrus. It works with anything that speaks the OpenAI chat-completions API: **LM Studio**, **Ollama**, **llama.cpp**, or a hosted router such as **OpenRouter**.

It's deliberately manual: nothing on this page runs by itself, and tags are only written when you press **Send tags**. Every option saves as you change it.

## Connecting a model

| Field | |
|---|---|
| Server URL | For example `http://192.168.1.50:1234` for LM Studio, or `https://openrouter.ai/api` for OpenRouter. `/v1` is added if it's missing. Nanako runs in Docker, so use the LLM machine's LAN address — not `localhost`. |
| API key | Sent as a bearer token. Not needed for LM Studio; required for OpenRouter. |
| Model | Press **↻** to load the server's model list, which also tests the connection. The list is sorted, so OpenRouter models group by provider. |

### Generation options

| Option | Default | |
|---|---|---|
| Max tokens | 2000 | The **total** output budget — including a reasoning model's hidden thinking |
| Temperature | 0.2 | Lower gives more consistent answers |
| Max image edge | 1024 px | Images are downscaled to this size and sent as JPEG |
| Reasoning effort | model default | Limits thinking on reasoning models (Gemini, o-series…): off, low, medium or high. Sent as OpenRouter's `reasoning` field; other servers ignore it |

> **Answers cut off mid-sentence?** A reasoning model spent most of *Max tokens* thinking, and the file shows a yellow **cut off at max tokens** badge. Raise Max tokens or set Reasoning effort to *low*. See [AI Vision responses are cut off](troubleshooting.md#ai-vision-responses-are-cut-off).

## Prompts and templates

The prompt is sent along with every image. Finish it by asking for a line like this:

```
TAGS: tag1, tag2, tag3
```

Nanako removes that line from the answer and turns it into editable tag suggestions.

**Templates** store prompts you reuse; *Describe + tags* and *Reaction classifier* are included.

- Choose a template from the list to load it into the prompt box.
- **Save** overwrites the selected template with the current prompt, and **Delete** removes it.
- Type a name and press **Save as template** to create a new one (an existing name is overwritten).

The optional **System prompt** is sent ahead of every request.

## Loading files

| Field | |
|---|---|
| Tag query | Comma-separated tags or `system:` predicates; leave empty for everything |
| File service / Tag service | The search domain |
| Limit | How many files to load (default 20) |
| Inbox only / Archive only | Restrict the search to inbox or archived files |

Videos are analyzed from Hydrus's thumbnail frame. Click a file's image to open **exactly what was sent** to the model.

## Analyzing and sending

- **Analyze** (or **Re-analyze**) runs one file. **Analyze all** runs every file without an answer, one at a time; **Stop** ends the batch.
- Edit the suggested tags in the box under each answer, then press **Send tags** — or **Send all** for every file with unsent suggestions.
- On a phone the endpoint and prompt sections are folded away once a model is set up; tap a title to open it. **Analyze all** and **Send all** stay at the top while you scroll through the results.
- The box autocompletes from your Hydrus tags: start typing (or edit) any tag in the list and matching tags appear with how many files carry them, across all your tag services. <kbd>↓</kbd> / <kbd>↑</kbd> pick one and <kbd>Enter</kbd>, <kbd>Tab</kbd> or a click puts it in place of what you typed; <kbd>Esc</kbd> closes the list. If the exact tag isn't in the list, nothing in your library has it yet — a quick way to catch a tag the model made up.

| Option | Default | |
|---|---|---|
| Tag service for "Send tags" | the AI tag service (`ai_tags`) | Where suggestions are written |
| Remove tag after send | empty | Deletes a queue tag once a file's tags are sent. For example, tag files `reaction:unsorted` to queue them, and they drop out of your query once done |
| Marker tag on send | off (`ai_tagged`) | Also stamps this tag on every file whose tags are sent |

## The response log

**Logs → AI Vision** keeps the complete, raw answer to every analysis (before the `TAGS:` line is removed), with the model, how long it took, any error, and a *truncated* badge when the answer hit the token limit. The last 200 are kept until the container restarts.

## Choosing a model

Any model that accepts images works. For large batches, a small fast model — a local Qwen-VL, or Gemini Flash or Claude Haiku through OpenRouter — is usually plenty, and at the default image size small hosted models cost very little per image.
