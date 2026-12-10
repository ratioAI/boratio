// @ts-check
// What the app keeps on the device (IndexedDB), per board:
//   boards   the last state loaded from the server, to show it without a connection
//   pending  own changes that have not been sent yet (made offline), including their pictures
// Every function swallows errors: without storage the app still works, only not offline.

const NAME = 'boratio', VERSION = 1;
export const BOARDS = 'boards', PENDING = 'pending';

/** @type {Promise<IDBDatabase> | null} */
let opening = null;

function open() {
    opening ??= new Promise((resolve, reject) => {
        const request = indexedDB.open(NAME, VERSION);
        request.onupgradeneeded = () => {
            const db = request.result;
            for (const store of [BOARDS, PENDING]) if (!db.objectStoreNames.contains(store)) db.createObjectStore(store);
        };
        request.onsuccess = () => resolve(request.result);
        request.onerror = () => reject(request.error);
        request.onblocked = () => reject(new Error('blocked'));
    });
    opening.catch(() => { opening = null; });
    return opening;
}

/** @template T @param {string} store @param {IDBTransactionMode} mode @param {(s: IDBObjectStore) => IDBRequest<T>} work @returns {Promise<T | null>} */
async function run(store, mode, work) {
    try {
        const db = await open();
        return await new Promise((resolve, reject) => {
            const tx = db.transaction(store, mode);
            const request = work(tx.objectStore(store));
            tx.oncomplete = () => resolve(request.result);
            tx.onerror = tx.onabort = () => reject(tx.error);
        });
    } catch {
        return null;
    }
}

export const get = (store, key) => run(store, 'readonly', s => s.get(key));
export const put = (store, key, value) => run(store, 'readwrite', s => s.put(value, key));
export const del = (store, key) => run(store, 'readwrite', s => s.delete(key));
export const keys = async store => (await run(store, 'readonly', s => s.getAllKeys())) ?? [];

/** Forgets everything (the profile was signed out on this device). */
export async function clear() {
    await run(BOARDS, 'readwrite', s => s.clear());
    await run(PENDING, 'readwrite', s => s.clear());
}
