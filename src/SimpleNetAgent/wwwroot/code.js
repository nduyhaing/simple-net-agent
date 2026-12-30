// Colors code in answers: comments, texts, numbers and keywords. It knows the general look of common languages,
// not their full grammar, and leaves languages it does not know as they are.

const C_LIKE = 'abstract as async await base bool boolean break byte case catch char class const constexpr continue debugger decimal default defer delegate delete do double else enum event export extends extern final finally float fn for foreach from fun func function get go goto if impl implements import in init instanceof int interface internal is let lock long match mut namespace native new null nullptr object operator out override package params private protected pub public readonly record ref return sealed select set short sizeof static str string struct super switch this throw throws trait true false try type typeof uint ulong undefined union unsafe use using val var virtual void volatile when where while with yield';
const SCRIPT = 'and as assert async await begin break case catch class continue def del do done echo elif else elsif end ensure esac except export exit fi finally for foreach from function global if import in is lambda local module nil none None nonlocal not null or param pass print process puts raise require rescue return self set switch then throw True False true false try unless until when while with yield';
const SQL = 'add all alter and as asc begin between by case check column commit constraint create cross database default delete desc distinct drop else end exists foreign from full group having if in index inner insert int into is join key left like limit not null offset on or order outer primary references returning right rollback select set table text then top transaction union unique update values varchar view when where with';

const words = list => new Set(list.split(' '));
const SLASHES = String.raw`\/\/[^\n]*|\/\*[^]*?(?:\*\/|$)`;
const HASH = String.raw`(?<![^\s;(){}])#[^\n]*`; // Only at the start of a word, so that $# and a#b stay code.
const TEXTS = String.raw`"(?:\\[^]|[^"\\\n])*"?|'(?:\\[^]|[^'\\\n])*'?`;

const FAMILIES = [
  ['c cpp c++ h cs csharp c# java js javascript jsx ts typescript tsx json jsonc go rust rs kotlin kt swift php scala dart',
    SLASHES, `${TEXTS}|\`(?:\\\\[^]|[^\`\\\\])*\`?`, words(C_LIKE)],
  ['css scss less', String.raw`\/\*[^]*?(?:\*\/|$)`, TEXTS, words('important')],
  ['py python rb ruby sh bash shell zsh powershell ps1 pwsh yaml yml toml ini dockerfile makefile r perl',
    HASH, String.raw`"""[^]*?(?:"""|$)|'''[^]*?(?:'''|$)|` + TEXTS, words(SCRIPT)],
  ['sql postgresql plsql tsql mysql', String.raw`--[^\n]*|\/\*[^]*?(?:\*\/|$)`, TEXTS, words(SQL), true],
  ['html xml xaml svg razor cshtml csproj vue', String.raw`<!--[^]*?(?:-->|$)`, String.raw`"[^"\n]*"?`, null],
].map(([names, comment, text, keywords, anyCase]) => ({
  names: words(names), keywords, anyCase,
  // In markup the names of tags take the place of keywords.
  parts: new RegExp(`(${comment})|(${text})|${keywords ? String.raw`([\p{L}_$][\p{L}\p{N}_$]*)|(\b\d[\p{N}\p{L}_.]*)` : String.raw`(<\/?[\w:.-]+|\/?>)|(?!)()`}`, 'gu'),
}));

/** Splits code into texts and colored elements. Joined together they are exactly the code. */
export function colorize(code, language) {
  const family = FAMILIES.find(f => f.names.has(language.toLowerCase()));
  if (!family || code.length > 50_000) return [code];
  const result = [];
  let at = 0;
  for (const match of code.matchAll(family.parts)) {
    const [all, comment, text, word] = match;
    const kind = comment ? 'comment' : text ? 'text' : !word ? 'number'
      : !family.keywords || family.keywords.has(family.anyCase ? word.toLowerCase() : word) ? 'keyword' : null;
    if (!kind) continue;
    if (match.index > at) result.push(code.slice(at, match.index));
    const node = document.createElement('span');
    node.className = `code-${kind}`;
    node.textContent = all;
    result.push(node);
    at = match.index + all.length;
  }
  if (at < code.length) result.push(code.slice(at));
  return result;
}
