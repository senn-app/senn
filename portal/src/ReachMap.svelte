<!-- What can reach what, as one list. On the phone it is a column, and at the desk style.css draws the server around it. -->
<script lang="ts">
  import type { Finding, GroupKey, Row as RowOfMap, View } from './read.ts';
  import Row from './Row.svelte';
  import { isSameText } from './sentence.ts';
  import { isBare } from './state.ts';
  import type { State } from './state.ts';
  import Text from './Text.svelte';
  import { words } from './words.ts';

  interface Props {
    view: View;
    given: State;
    onopen: (row: RowOfMap) => void;
    onquestion: (question: Finding) => void;
    onholes: (found: Finding) => void;
  }
  const { view, given, onopen, onquestion, onholes }: Props = $props();
  // The same doubt about every group is said once, above them. Then a group without rows does not say that we saw none.
  const blind = $derived(view.groups.every(group => isSameText(group.blind, view.groups[0]?.blind ?? null)) ? view.groups[0]?.blind ?? null : null);
  // Nothing outside comes to these, so they stand inside, away from the wall.
  const inside = (key: GroupKey): boolean => key === 'server' || key === 'containers';
  // Without a door, the wall would stand beside empty lines.
  const hasDoors = $derived(view.groups.some(group => !inside(group.key) && group.rows.length > 0));
</script>

<section class="map-part" aria-labelledby="map" data-part="map">
  <h2 id="map" tabindex="-1">{words.map}</h2>
  {#if view.rows.length > 0}<p class="small map-head">{words.mapHead}{' '}<span class="map-tap">{words.mapTap}</span></p>{/if}
  {#if blind !== null}<p class="maybe-more map-doubt"><b>{words.maybeMore}</b> <span><Text text={blind} /></span></p>{/if}
  <div class={['groups', { 'no-doors': !hasDoors }]}>
    {#each view.groups as group (group.key)}
      <!-- Each heading is a part of its own. What was not read for the group holds for every one of them, so each says it. -->
      {#each group.parts as { title, rows }, p (p)}
        <!-- The one place where the page leaves the order of the file: "program not read" would stand there on line after line. -->
        {const bare = $derived(inside(group.key) ? rows.filter(isBare) : [])}
        <div class={['group', inside(group.key) ? 'inside' : 'doors']}>
          <div class="group-label">
            <h3 id="group-{group.key}-{p}"><Text text={title} /></h3>
            {#if group.blind !== null && blind === null}<p class="maybe-more"><b>{words.maybeMore}</b> <span><Text text={group.blind} /></span></p>{/if}
            {#if rows.length === 0 && (group.blind === null || blind !== null)}<p class="for-all">{blind === null ? words.emptyGroup : words.cannotSay}</p>{/if}
            {#if group.notRead.length > 0}
              <p class="for-all">{#if rows.length > 0}{words.forEach}{/if}{#each group.notRead as text, i (i)}{i > 0 || rows.length > 0 ? ' ' : ''}<span><Text {text} /></span>{/each}</p>
            {/if}
          </div>
          {#if rows.length > 0}
            <ul class="rows" aria-labelledby="group-{group.key}-{p}">
              {#each rows.filter(row => !bare.includes(row)) as row (row.index)}<Row {view} {row} {given} {onopen} {onquestion} {onholes} />{/each}
              {#if bare.length > 0}
                <li class="bare">
                  <p id="bare-{group.key}-{p}">{words.noPrograms}</p>
                  <ul aria-labelledby="bare-{group.key}-{p}">
                    {#each bare as row (row.index)}<Row {view} {row} bare {given} {onopen} {onquestion} {onholes} />{/each}
                  </ul>
                </li>
              {/if}
            </ul>
          {/if}
        </div>
      {/each}
    {/each}
  </div>
  {#each view.below as text, i (i)}<p class="small below"><Text {text} /></p>{/each}
</section>
