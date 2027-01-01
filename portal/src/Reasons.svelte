<!-- What comes after a tap on an answer: the reasons to tap, or a field for own words. -->
<script lang="ts">
  import { tick } from 'svelte';
  import { slide } from 'svelte/transition';
  import Holds from './Holds.svelte';
  import { quick } from './motion.ts';
  import type { Finding, Part } from './read.ts';
  import type { Pick } from './state.ts';
  import Text from './Text.svelte';
  import { words } from './words.ts';

  interface Props {
    question: Finding;
    part: Part;
    pick: Pick;
    onanswer: (part: Part, why: string) => void;
    ondraft: (part: Part, draft: Partial<Pick>) => void;
  }
  const { question, part, pick, onanswer, ondraft }: Props = $props();

  let field: HTMLInputElement | undefined = $state();
  // For "not true" there is nothing to tap: only the person knows what is so.
  const reasons = $derived(pick.says === 'not_true' ? [] : question.reasons?.[pick.says] ?? []);

  const save = (): void => {
    const why = pick.own.trim();
    if (why) {
      onanswer(part, why);
    } else {
      field?.focus();
    }
  };
  const onkeydown = (event: KeyboardEvent): void => {
    // With an input method, Enter picks a word. Safari tells it only by the number 229.
    if (event.key === 'Enter' && !event.isComposing && event.keyCode !== 229) {
      save();
    }
  };
  const openOwn = async (): Promise<void> => {
    ondraft(part, { ownOpen: !pick.ownOpen });
    await tick();
    field?.focus();
  };
</script>

<div class="reasons" transition:slide={quick()}>
  {#if reasons.length > 0}
    <div class="chips">
      {#each reasons as reason, i (i)}
        <button type="button" class="chip" onclick={() => onanswer(part, reason)}>{reason}</button>
      {/each}
      <button type="button" class="chip" aria-expanded={pick.ownOpen} onclick={() => void openOwn()}>{words.own}</button>
    </div>
  {/if}
  {#if reasons.length === 0 || pick.ownOpen}
    <div class="own" transition:slide={quick()}>
      <label for="own-{part.key}" class={{ ask: reasons.length === 0, hidden: reasons.length > 0 }}>{words.own}</label>
      <div>
        <!-- Some browsers send what is typed to their maker to check the spelling. -->
        <input id="own-{part.key}" type="text" maxlength="200" autocomplete="off" spellcheck="false" bind:this={field} bind:value={() => pick.own, own => ondraft(part, { own })} {onkeydown}>
        <button type="button" class="save" onclick={save}>{words.save}</button>
      </div>
    </div>
  {/if}
  {#if pick.says === 'not_intended' && question.todo !== null}<p class="todo"><b>{words.todo}:</b> <Text text={question.todo} /></p>{/if}
  <Holds {part} here={pick} />
  {#if pick.says === 'not_intended'}<p class="small">{words.goesToFix}</p>{/if}
</div>
