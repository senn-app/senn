<!-- One row of the map. On the phone and at the desk it is the same element, and style.css draws it. -->
<script lang="ts">
  import { slide } from 'svelte/transition';
  import { quick } from './motion.ts';
  import Found from './Found.svelte';
  import Holds from './Holds.svelte';
  import Name from './Name.svelte';
  import { holeCounts } from './phrases.ts';
  import Reach from './Reach.svelte';
  import type { Finding, Row, View } from './read.ts';
  import Said from './Said.svelte';
  import { asking, holesAnswers, ownAnswer, statusAnswers } from './state.ts';
  import type { State } from './state.ts';
  import Text from './Text.svelte';
  import Thing from './Thing.svelte';
  import { say, words } from './words.ts';

  interface Props {
    view: View;
    row: Row;
    // Whether it stands among those whose program was not read. Then the row does not say it again.
    bare?: boolean;
    given: State;
    onopen: (row: Row) => void;
    onquestion: (question: Finding) => void;
    onholes: (found: Finding) => void;
  }
  const { view, row, bare = false, given, onopen, onquestion, onholes }: Props = $props();

  const open = $derived(given.rows.has(row.index));
  const waiting = $derived(asking(given.answers, row));
  const said = $derived(statusAnswers(given.answers, row));
  const answers = $derived(waiting.length > 1 ? say(words.asksYouMany, { count: waiting.length })
    : waiting.length === 1 ? words.asksYou
    : said.count > 0 && said.says.length === 0 ? say(words.statusOf, said)
    : said.says.map(says => words.answerInText[says]).join(', '));
  const counts = $derived(row.holes && holeCounts(row.holes));
  const holesText = $derived(counts === null ? null : say(row.holesNotChecked === null ? words.holes : words.holesAtLeast, { counts }));
  const holes = $derived(holesAnswers(given.answers, row));
  const answered = $derived(holes.says.length > 0 ? say(words.holesAnswer, { answer: holes.says.map(says => words.answerInText[says]).join(', ') })
    : holes.count > 0 ? say(words.holesAnswerOf, holes) : null);
  const own = $derived(ownAnswer(row));
  // Beside an answer to the known holes, the other answer says that it is about something else.
  const others = $derived(counts !== null && holes.says.length > 0 && own === null && waiting.length === 0 && answers !== '' ? row.about.length - row.holesFindings.length : 0);
  const status = $derived(others === 0 ? answers : others === 1 ? say(words.statusOther.one, { status: answers }) : say(words.statusOther.many, { count: others, status: answers }));
  // What a screen reader says after the name of the row.
  const described = $derived([row.aboutTargets.length > 0 && 'targets', others > 0 && 'holes', status !== '' && 'status'].filter(Boolean).map(what => `${what}-${row.index}`).join(' '));
</script>

<li class={['row', { hot: waiting.length > 0, open }]}>
  <div class="head">
    <!-- At the desk the known holes stand beside the name, or below it when there is no room, and the answer stands right of both. -->
    <div class="what">
      <button type="button" class="door" id="row-{row.index}" aria-expanded={open} aria-describedby={described === '' ? undefined : described} onclick={() => onopen(row)}>
        <span class="name">{#if row.port}{row.port.number}{' '}<small class={row.port.protocol}>{row.port.protocol}</small>{:else}<Name name={row.what} appKind={row.appKind} />{/if}</span>
        {#if row.leadsTo.length > 0 || (row.missing !== null && !bare)}
          <span class="wire"><span class="hidden">{' '}{words.leadsTo}{' '}</span></span>
          <span class="programs">
            {#each row.leadsTo as to (to)}<span class={['program', { port: to.port }]}><Thing name={to.name} appKind={to.appKind} port={to.port} /></span>{:else}<span class="program none">{words.missing[row.missing ?? 'program']}</span>{/each}
          </span>
        {/if}
      </button>
      <!-- Before a tap already. Otherwise a target where nothing listens would look like one that answers. -->
      {#if row.aboutTargets.length > 0}<span class="targets" id="targets-{row.index}">{#each row.aboutTargets as text, i (i)}{i > 0 ? ' ' : ''}<span><Text {text} /></span>{/each}</span>{/if}
      {#if counts !== null}
        <span class="holes" id="holes-{row.index}">
          {#if row.holesFindings[0]}
            {const named = $derived(row.holesFindings[0])}
            <button type="button" onclick={() => onholes(named)}>{holesText}</button>
          {:else}{holesText}{/if}{#if answered !== null}{' '}<span class="holes-answer">{answered}</span>{/if}
        </span>
      {:else if row.holesNotChecked !== null && !(row.holes && view.isHolesDoubtShared)}
        <span class="holes">{row.holes ? words.holesNotAllChecked : words.holesNotChecked}</span>
      {/if}
    </div>
    {#if status !== ''}<span class="status" id="status-{row.index}">{status}</span>{/if}
  </div>
  {#if open}
    <div class="detail" transition:slide={quick()}>
      <dl class="facts">
        {#if row.wholeNames.length > 0}<div><dt>{row.hasShortened ? words.shortenedName : words.wholeName}</dt><dd>{#each row.wholeNames as name, i (i)}{i > 0 ? ', ' : ''}<Name {name} />{/each}</dd></div>{/if}
        {#if view.compared && row.changed.length > 0}
          <div><dt>{words.compared[view.compared.kind].title}</dt><dd>{#each row.changed as text, i (i)}<span><Text {text} /></span>{' '}{/each}</dd></div>
        {/if}
        {#if row.address !== null}<div><dt>{words.address}</dt><dd><Text text={row.address} /></dd></div>{/if}
        <Reach restsOn={row.restsOn} notRead={row.notRead} />
        <div>
          <dt>{words.knownHoles}</dt>
          <dd>
            {#if counts !== null}{say(row.holesNotChecked !== null ? (row.images > 1 ? words.holesFoundAtLeastMany : words.holesFoundAtLeast) : row.images > 1 ? words.holesFoundMany : words.holesFound, { counts })}{#if row.holesFindings.length === 0}{' '}{words.holesUnnamed}{/if}
            {:else if row.holes}{row.holesNotChecked === null ? words.noHoles : words.noHolesInPart}
            {/if}
            {#if row.holesNotChecked !== null}{' '}<Text text={row.holesNotChecked} />
            {:else if row.holes === null && row.isPort && row.leadsTo.length === 0}{words.holesNoProgram}
            {:else if row.holes === null}{row.hasContainer ? words.holesNobody : words.holesOnlyImages}{/if}
          </dd>
        </div>
      </dl>
      {#if own}
        <div class="about">
          <Said part={{ answer: own }} />
          <Holds part={{ covers: null, until: null, answer: own }} />
        </div>
      {/if}
      {#each row.about as found (found.key)}
        <div class="about">
          <Found {view} {found} answers={given.answers} place="row-{row.index}" level={4}>
            {#if waiting.includes(found)}
              <button type="button" class="link" aria-describedby="row-{row.index}-{found.key}" onclick={() => onquestion(found)}>{words.showQuestion}</button>
            {/if}
          </Found>
        </div>
      {/each}
    </div>
  {/if}
</li>
