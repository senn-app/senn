<!-- A name from the server. It is an element of its own, so that it neither ends a sentence of the page nor turns its order
     around. A name with a blank or with words of the page in it stands in quotation marks, and a screen reader says that it
     is a name. A long one goes on in the next line after a slash, a dot, a hyphen or an underscore, and inside a word only when that is not enough. -->
<script lang="ts">
  import { noName } from './ids.ts';
  import type { Named } from './ids.ts';
  import { isMarked } from './phrases.ts';
  import { words } from './words.ts';

  interface Props {
    name: string;
    // The kind of an app, when its name alone does not tell it apart. It is Senn's word and no part of the name.
    // Or it says that these are Senn's words for a name that it could not read.
    appKind?: Named['appKind'];
  }
  const { name, appKind = null }: Props = $props();
  const marked = $derived(isMarked(name));
  // Safari lets the last line of a text of some thousand signs run out of its box. So no piece is that long.
  const pieces = $derived(name.split(/(?<=[/._-])(?=[^/._-])/).flatMap(piece => piece.match(/.{1,1000}/gsu) ?? []));
</script>

{#if appKind === noName}<span class="no-name">{name}</span>{:else}{#if marked}<span class="hidden">{words.theName}{' '}</span>“{/if}<bdi>{#each pieces as piece, i (i)}{#if i > 0}<wbr>{/if}{piece}{/each}</bdi>{#if marked}”{/if}{#if appKind !== null}{' '}({appKind}){/if}{/if}
