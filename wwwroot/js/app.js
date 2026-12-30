'use strict';

const $ = (id) => document.getElementById(id);
const TOKEN_KEY = 'remoteprint.token';
const EXTENSIONS = /\.(pdf|png|jpe?g|docx?)$/i;
const WORD = /\.docx?$/i;

let token = localStorage.getItem(TOKEN_KEY) || '';
// Cada item: { file, url, state: 'pending' | 'sending' | 'done' | 'failed', message }
let items = [];
let previewed = null;
let busy = false;
let started = false;
let limits = { maxUploadSizeMB: 25, maxCopies: 10, authRequired: true };

function toast(message, type = 'success') {
  const element = document.createElement('div');
  element.className = `toast ${type}`;
  element.textContent = message;
  $('toasts').append(element);
  setTimeout(() => element.remove(), 7000);
}

async function api(url, options = {}) {
  const headers = token ? { 'X-Access-Token': token } : {};
  let response;
  try {
    response = await fetch(url, { ...options, headers });
  } catch {
    throw new Error('Sem conexão com o servidor.');
  }
  if (options.blob && response.ok) {
    return response.blob();
  }
  const data = await response.json().catch(() => ({}));
  if (response.status === 401) {
    showLogin();
  }
  if (!response.ok) {
    const error = new Error(data.message || `Erro ${response.status}.`);
    error.status = response.status;
    throw error;
  }
  return data;
}

function showLogin() {
  $('login').hidden = false;
  $('app').hidden = true;
}

function showApp() {
  $('login').hidden = true;
  $('app').hidden = false;
  $('logout').hidden = !limits.authRequired;
}

const pending = () => items.filter((item) => item.state === 'pending' || item.state === 'failed');

function updateButton() {
  const count = pending().length;
  $('submit').disabled = busy || !count || !$('printer').value;
  $('submit-label').textContent = busy
    ? 'Enviando para impressão...'
    : count > 1 ? `Imprimir ${count} Documentos` : 'Imprimir Documento';
  $('clear').hidden = busy || !items.length;
}

function setBusy(value) {
  busy = value;
  $('submit').classList.toggle('busy', value);
  updateButton();
}

function formatSize(bytes) {
  return bytes < 1024 * 1024
    ? `${Math.max(1, Math.round(bytes / 1024))} KB`
    : `${(bytes / 1024 / 1024).toFixed(1).replace('.', ',')} MB`;
}

function row(title, detail, className, onSelect) {
  const item = document.createElement('li');
  item.className = `item ${className}`;
  const info = document.createElement(onSelect ? 'button' : 'div');
  info.className = 'info';
  if (onSelect) {
    info.type = 'button';
    info.addEventListener('click', onSelect);
  }
  const strong = document.createElement('strong');
  strong.textContent = title;
  const small = document.createElement('small');
  small.textContent = detail;
  info.append(strong, small);
  item.append(info);
  return item;
}

function renderFiles() {
  const labels = { pending: 'Pronto', sending: 'Enviando…', done: 'Enviado', failed: 'Falhou' };
  $('files').replaceChildren(...items.map((item) => {
    const detail = [formatSize(item.file.size), item.message || labels[item.state]].join(' · ');
    const element = row(item.file.name, detail, `${item.state}${item === previewed ? ' active' : ''}`, () => preview(item));
    if (item.state !== 'sending') {
      const remove = document.createElement('button');
      remove.type = 'button';
      remove.className = 'ghost';
      remove.textContent = '✕';
      remove.setAttribute('aria-label', `Remover ${item.file.name}`);
      remove.addEventListener('click', () => removeItem(item));
      element.append(remove);
    }
    return element;
  }));
  updateButton();
}

function preview(item) {
  previewed = item;
  const name = item ? item.file.name : '';
  const isWord = WORD.test(name);
  // Word é mostrado pelo PDF que o servidor converte; enquanto não chega, não há endereço.
  const pdfUrl = !item ? null : isWord ? item.pdfUrl : /\.pdf$/i.test(name) ? item.url : null;
  const isImage = !!item && !isWord && !pdfUrl;
  // Celulares geralmente não mostram PDF dentro da página; oferecem o link.
  const inline = !!pdfUrl && navigator.pdfViewerEnabled !== false;
  $('preview-empty').hidden = !!item;
  $('paper').hidden = !isImage;
  $('preview-pdf').hidden = !inline;
  $('preview-open').hidden = !pdfUrl;
  $('preview-name').textContent = name;
  $('preview-status').textContent = isWord && !pdfUrl ? item.previewError || 'Convertendo para pré-visualização…' : '';
  if (!inline) {
    $('preview-pdf').removeAttribute('src');
  } else if ($('preview-pdf').getAttribute('src') !== pdfUrl) {
    $('preview-pdf').src = pdfUrl;
  }
  if (pdfUrl) {
    $('preview-open').href = pdfUrl;
  }
  if (isImage) {
    $('preview-image').src = item.url;
  }
  renderFiles();
  if (isWord && !item.pdfUrl && !item.previewError && !item.converting) {
    convertPreview(item);
  }
}

async function convertPreview(item) {
  item.converting = true;
  const body = new FormData();
  body.append('file', item.file);
  try {
    const pdf = await api('/api/preview', { method: 'POST', body, blob: true });
    item.pdfUrl = URL.createObjectURL(new Blob([pdf], { type: 'application/pdf' }));
  } catch (error) {
    item.previewError = error.message;
  }
  item.converting = false;
  if (!items.includes(item)) {
    release(item);
  } else if (previewed === item) {
    preview(item);
  }
}

function release(item) {
  URL.revokeObjectURL(item.url);
  if (item.pdfUrl) {
    URL.revokeObjectURL(item.pdfUrl);
  }
}

function addFiles(list) {
  let first = null;
  for (const file of list) {
    if (!EXTENSIONS.test(file.name)) {
      toast(`${file.name}: envie PDF, PNG, JPG, DOC ou DOCX.`, 'error');
    } else if (WORD.test(file.name) && !limits.wordSupported) {
      toast(`${file.name}: instale o LibreOffice no computador servidor para imprimir Word.`, 'error');
    } else if (file.size > limits.maxUploadSizeMB * 1024 * 1024) {
      toast(`${file.name}: excede ${limits.maxUploadSizeMB} MB.`, 'error');
    } else {
      // O tipo é definido pela extensão para o navegador nunca tratar o conteúdo como página.
      const type = /\.pdf$/i.test(file.name) ? 'application/pdf' : /\.png$/i.test(file.name) ? 'image/png'
        : WORD.test(file.name) ? 'application/octet-stream' : 'image/jpeg';
      const item = { file, url: URL.createObjectURL(new Blob([file], { type })), state: 'pending', message: '' };
      items.push(item);
      first = first || item;
    }
  }
  $('file').value = '';
  if (first) {
    preview(first);
  } else {
    renderFiles();
  }
}

function removeItem(item) {
  items = items.filter((other) => other !== item);
  release(item);
  if (previewed === item) {
    preview(items[0] || null);
  } else {
    renderFiles();
  }
}

async function loadPrinters() {
  const select = $('printer');
  const previous = select.value;
  $('refresh').disabled = true;
  try {
    const data = await api('/api/printers');
    select.replaceChildren(...data.printers.map((name) => {
      const label = name === data.defaultPrinter ? `${name} (padrão)` : name;
      return new Option(label, name);
    }));
    select.value = data.printers.includes(previous) ? previous : data.selectedPrinter;
    showApp();
    loadAddresses();
  } catch (error) {
    select.replaceChildren();
    if (error.status !== 401) {
      showApp();
    }
    toast(error.message, 'error');
  } finally {
    $('refresh').disabled = false;
    updateButton();
    loadQueue();
  }
}

async function loadAddresses() {
  try {
    const data = await api('/api/ipp');
    $('ipp-open').hidden = !data.openAddress;
    $('ipp-open').textContent = data.openAddress
      ? `Mac, sem senha: Ajustes > Impressoras > Adicionar > IP. Endereço: ${data.openAddress} · Protocolo: IPP · Fila: ipp/print (${data.openPrinter || 'nenhuma impressora física'}) · Usar: AirPrint.`
      : '';
    const addresses = data.printers;
    if (data.openAddress) {
      $('lpadmin').textContent = `sudo lpadmin -p RemotePrint -E -v "ipp://${data.openAddress}/ipp/print" -m everywhere`;
      $('lpadmin-note').textContent = 'Copie e cole como está: não pede usuário nem senha do RemotePrint. O sudo pede a senha do próprio computador.';
    }
    renderList('ipp-list', addresses.map((address) => {
      const element = row(address.name, address.url, '');
      const copy = document.createElement('button');
      copy.type = 'button';
      copy.className = 'ghost';
      copy.textContent = 'Copiar';
      copy.addEventListener('click', () => {
        // Sem HTTPS, navigator.clipboard não existe: seleciona para o usuário copiar.
        const range = document.createRange();
        range.selectNodeContents(element.querySelector('small'));
        window.getSelection().removeAllRanges();
        window.getSelection().addRange(range);
        document.execCommand('copy');
        toast('Endereço copiado.');
      });
      element.append(copy);
      return element;
    }), 'Nenhuma impressora.');
  } catch {
    renderList('ipp-list', [], 'Não foi possível obter os endereços.');
  }
}

async function waitForJob(result) {
  while (result.status === 'queued' || result.status === 'processing') {
    await new Promise((resolve) => setTimeout(resolve, 2000));
    result = await api(`/api/jobs/${encodeURIComponent(result.jobId)}`);
  }
  if (!result.success) {
    throw new Error(result.message);
  }
  return result;
}

async function print(event) {
  event.preventDefault();
  if (busy || !pending().length) {
    return;
  }
  const copies = Number($('copies').value);
  if (!Number.isInteger(copies) || copies < 1 || copies > limits.maxCopies) {
    toast(`A quantidade de cópias deve estar entre 1 e ${limits.maxCopies}.`, 'error');
    return;
  }
  const printerName = $('printer').value;
  for (const item of pending()) {
    item.state = 'pending';
    item.message = '';
  }

  setBusy(true);
  let sent = 0;
  let failed = 0;
  // Um de cada vez, na ordem da lista; arquivos adicionados durante o envio entram no fim.
  let item;
  while ((item = items.find((i) => i.state === 'pending'))) {
    item.state = 'sending';
    renderFiles();
    const body = new FormData();
    body.append('file', item.file);
    body.append('printerName', printerName);
    body.append('copies', String(copies));
    try {
      const result = await waitForJob(await api('/api/print', { method: 'POST', body }));
      item.state = 'done';
      item.message = result.message;
      sent++;
    } catch (error) {
      item.state = 'failed';
      item.message = error.message;
      failed++;
      if (error.status === 401 || error.status === 429) {
        break;
      }
    }
    renderFiles();
    loadQueue();
  }
  renderFiles();
  setBusy(false);
  if (failed) {
    toast(`${sent} enviado(s), ${failed} com erro. Veja a lista.`, 'error');
  } else {
    toast(sent === 1 ? 'Documento enviado para a impressora com sucesso!' : `${sent} documentos enviados para a impressora.`);
  }
}

function renderList(id, rows, emptyText) {
  if (!rows.length) {
    const empty = document.createElement('li');
    empty.className = 'empty';
    empty.textContent = emptyText;
    rows = [empty];
  }
  $(id).replaceChildren(...rows);
}

async function loadQueue() {
  if ($('app').hidden || document.hidden) {
    return;
  }
  try {
    const data = await api(`/api/queue?printer=${encodeURIComponent($('printer').value)}`);
    const states = { queued: 'Na fila', processing: 'Enviando ao Windows', submitted: 'Enviado ao Windows', failed: 'Falhou' };
    renderList('queue-jobs', data.jobs.map((job) => {
      const time = new Date(job.createdAt).toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' });
      const status = job.status === 'failed' ? `Falhou: ${job.message}` : states[job.status];
      return row(job.name, `${time} · ${job.printer} · ${job.copies} cópia(s) · ${status}`, job.status);
    }), 'Nenhum trabalho ainda.');
    renderList('queue-spooler', data.spooler.map((job) => {
      const pages = job.totalPages ? ` · página ${job.pagesPrinted} de ${job.totalPages}` : '';
      return row(job.document, `${job.status}${pages}`, '');
    }), data.spoolerError || 'A fila do Windows está vazia.');
  } catch {
    // A situação do servidor já aparece no topo; a próxima atualização tenta de novo.
  }
}

async function checkHealth() {
  const status = $('status');
  try {
    const data = await api('/api/health');
    limits = data;
    $('copies').max = data.maxCopies;
    $('word-notice').classList.toggle('missing', !data.wordSupported);
    if (!data.wordSupported) {
      $('word-notice').textContent = 'Word (.doc e .docx) indisponível: instale o LibreOffice no computador servidor.';
    }
    status.textContent = 'Servidor online';
    status.className = 'status online';
    if (!started) {
      started = true;
      if (data.authRequired && !token) {
        showLogin();
      } else {
        await loadPrinters();
      }
    }
  } catch {
    status.textContent = 'Servidor offline';
    status.className = 'status offline';
  }
}

$('login-form').addEventListener('submit', async (event) => {
  event.preventDefault();
  token = $('token').value.trim();
  localStorage.setItem(TOKEN_KEY, token);
  $('token').value = '';
  await loadPrinters();
});

$('logout').addEventListener('click', () => {
  token = '';
  localStorage.removeItem(TOKEN_KEY);
  showLogin();
});

$('print-form').addEventListener('submit', print);
$('refresh').addEventListener('click', loadPrinters);
$('printer').addEventListener('change', () => {
  updateButton();
  loadQueue();
});
$('clear').addEventListener('click', () => {
  for (const item of items) {
    release(item);
  }
  items = [];
  preview(null);
});
$('file').addEventListener('change', (event) => addFiles(event.target.files));
$('preview-image').addEventListener('load', (event) => {
  $('paper').classList.toggle('landscape', event.target.naturalWidth > event.target.naturalHeight);
});

const dropzone = $('dropzone');
dropzone.addEventListener('click', () => $('file').click());
dropzone.addEventListener('keydown', (event) => {
  if (event.key === 'Enter' || event.key === ' ') {
    event.preventDefault();
    $('file').click();
  }
});

// Impede o navegador de abrir o arquivo quando ele é solto fora da área.
for (const type of ['dragover', 'drop']) {
  window.addEventListener(type, (event) => event.preventDefault());
}
dropzone.addEventListener('dragover', () => dropzone.classList.add('dragging'));
dropzone.addEventListener('dragleave', () => dropzone.classList.remove('dragging'));
dropzone.addEventListener('drop', (event) => {
  dropzone.classList.remove('dragging');
  addFiles(event.dataTransfer.files);
});

checkHealth();
setInterval(checkHealth, 15000);
setInterval(loadQueue, 3000);
