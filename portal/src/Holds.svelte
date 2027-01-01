<!-- What an answer covers, and until when. An answer from the file is for what it says itself. What the finding says now can
     be something newer, so that is only for an answer that comes now. -->
<script lang="ts">
  import type { Part } from './read.ts';
  import Say from './Say.svelte';
  import { isSameText } from './sentence.ts';
  import { answerOf } from './state.ts';
  import type { Given } from './state.ts';
  import { phrase, words } from './words.ts';

  interface Props {
    part: Pick<Part, 'covers' | 'until' | 'answer'> & Partial<Pick<Part, 'later'>>;
    // An answer that was given, or only picked, on this page.
    here?: Pick<Given, 'says'> | undefined;
  }
  const { part, here }: Props = $props();
  const before = $derived(here ? null : answerOf(part));
  // One that a later answer took the place of, or that was taken back.
  const older = $derived(!here && part.later ? part.answer : null);
</script>

{#if older && older.covers !== null}<div class="small"><Say phrase={phrase(words.coversThen, { covers: older.covers })} /></div>{/if}
{#if older && older.until !== null}<div class="small"><Say phrase={phrase(words.untilThen, { until: older.until })} /></div>{/if}
{#if before && before.covers !== null}<div class="small"><Say phrase={phrase(words.covers, { covers: before.covers })} /></div>{/if}
{#if before && before.until !== null}<div class="small"><Say phrase={phrase(words.until, { until: before.until })} /></div>{/if}
{#if part.covers !== null && !isSameText(part.covers, before?.covers ?? null)}
  <div class="small"><Say phrase={phrase(here ? words.covers : words.coversNow, { covers: part.covers })} /></div>
{/if}
{#if here?.says !== 'not_intended' && part.until !== null && !isSameText(part.until, before?.until ?? null)}
  <div class="small"><Say phrase={phrase(here ? words.until : words.untilNow, { until: part.until })} /></div>
{/if}
