// Optional offline regression test. Run with node tests/WorksDomTests.js.
// Execute only the application's own listing function with synthetic cards.
const fs = require('node:fs')
const path = require('node:path')
const vm = require('node:vm')
const assert = require('node:assert/strict')
const code = fs.readFileSync(path.join(__dirname, '../src/Profile.cs'), 'utf8')
const block = code.match(/internal const string ReadWorks = @"([\s\S]*?)\r?\n\)";/)
assert.ok(block, 'Could not find the desktop list reader')
const user = 'authorExample'
const origin = 'https://www.douyin.com'
let scrolls = 0
const cards = []
const root = {
  innerText: '已经到底了',
  querySelectorAll: () => cards,
  querySelector: () => null,
  getClientRects: () => [1]
}
const sandbox = {
  location: {origin, pathname: '/user/' + user, href: origin + '/user/' + user},
  URL,
  document: {
    querySelector: name => name.includes('user-post-list') ? root : null,
    querySelectorAll: () => []
  }
}
const read = vm.runInNewContext(block[1].replace(/""/g, '"') + '\n)', sandbox)
const run = (ids, advance = true) => JSON.parse(read(user, advance, ids))
function card(id) {
  return {
    href: origin + '/video/' + id,
    matches: () => true,
    closest: () => null,
    querySelector: () => null,
    getAttribute: () => '',
    getClientRects: () => [1],
    scrollIntoView: () => { scrolls++ }
  }
}
const ids = Array.from({length: 1251}, (_, i) => '700000000000000' + String(i).padStart(4, '0'))
for (const id of ids) cards.push(card(id), card(id))
assert.equal(run([], 'status').state, 'ready')
assert.equal(run([], 'top').state, 'reset')
const loaded = []
let page
do {
  page = run(loaded)
  assert.ok(page.aweme_list.length > 0 && page.aweme_list.length <= 128)
  loaded.push(...page.aweme_list.map(item => item.aweme_id))
  assert.ok(loaded.length <= ids.length)
} while (page.has_more)
assert.deepEqual(loaded, ids)
assert.equal(scrolls, 0)
const previous = ids.slice(0, 1009)
page = run(previous)
assert.equal(page.has_more, true)
assert.deepEqual(page.aweme_list.map(item => item.aweme_id), ids.slice(1009, 1137))
page = run(ids)
assert.equal(page.has_more, false)
assert.equal(page.aweme_list.length, 0)
root.innerText = '作品'
page = run(ids)
assert.equal(page.rendered, true)
assert.equal(scrolls, 1)
assert.equal(page.aweme_list.length, 0)
cards.push(card('7000000000000001251'))
assert.equal(run(ids, false).aweme_list.length, 1)
console.log('PASS: 1251 posts, repeated cards, 1024 boundary, restored list, final page and scroll.')

