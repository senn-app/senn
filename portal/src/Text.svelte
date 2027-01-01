<!-- A sentence from the file, as it is. A name from the machine in it has a line around it, so that nobody takes it for Senn's
     words, and so has a whole sentence that Senn could not split. An option of a command, such as --java, stays on one line. -->
<script lang="ts">
  import Named from './Named.svelte';
  import { piecesOf, signsBefore, signsBehind } from './sentence.ts';
  import type { Piece, Sentence } from './sentence.ts';
  import { words } from './words.ts';

  interface Props {
    text: Sentence;
  }
  const { text }: Props = $props();
  const all = $derived(piecesOf(text));
  const isNamed = (piece: Piece | undefined): boolean => typeof piece === 'object' && piece.kind !== 'unsplit';
  // The page's words beside a name, without the signs that stand at the name already.
  const wordsAt = (piece: string, i: number): string =>
    piece.slice(isNamed(all[i - 1]) ? signsBehind(piece).length : 0, piece.length - (isNamed(all[i + 1]) ? signsBefore(piece).length : 0));
  // Every second piece is an option or a command.
  const options = (piece: string): string[] => piece.split(/(?<![\w-])(--[a-z][\w-]*|senn checkup)(?![\w-])/i);
</script>

{#each all as piece, i (i)}{#if typeof piece === 'string'}{#each options(wordsAt(piece, i)) as one, o (o)}{#if o % 2 === 1}<span class="whole">{one}</span>{:else}{one}{/if}{/each}{:else if piece.kind === 'unsplit'}<bdi class="unsplit"><span class="hidden">{words.unsplit}{' '}</span>{piece.text}</bdi>{:else}<Named name={piece.text} before={signsBefore(all[i - 1])} behind={signsBehind(all[i + 1])} />{/if}{/each}
