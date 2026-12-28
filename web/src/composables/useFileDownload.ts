import { ref } from 'vue'
import api from '@/api'
import { downloadBlob, readBlobProblemDetail } from '@/lib/downloadFile'

export function useFileDownload() {
  const getFile = api.Files.useGetFile()
  const problem = ref('')

  const download = async (fileId: string, fileName: string, fallback: string) => {
    if (getFile.isPending.value) {
      return
    }
    problem.value = ''
    try {
      const response = await getFile.mutateAsync({ fileId, disposition: 'download' })
      downloadBlob(new Blob([response.data]), fileName)
    } catch (error) {
      problem.value = (await readBlobProblemDetail(error)) ?? fallback
    }
  }

  return { download, problem, pending: getFile.isPending }
}
