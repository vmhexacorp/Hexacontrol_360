import { createBrowserRouter } from 'react-router-dom'
import { Layout } from './Layout'
import { Executive } from '../pages/Executive'
import { Posture } from '../pages/Posture'
import { Advisor } from '../pages/Advisor'
import { Readiness } from '../pages/Readiness'
import { Plan } from '../pages/Plan'
import { Approval } from '../pages/Approval'
import { Onboarding } from '../pages/Onboarding'
import { Report } from '../pages/Report'
import { InvestigateSignIn } from '../pages/InvestigateSignIn'

export const router = createBrowserRouter([
  {
    element: <Layout />,
    children: [
      { path: '/', element: <Executive /> },
      { path: '/posture', element: <Posture /> },
      { path: '/advisor', element: <Advisor /> },
      { path: '/readiness', element: <Readiness /> },
      { path: '/plan', element: <Plan /> },
      { path: '/approval', element: <Approval /> },
      { path: '/onboarding', element: <Onboarding /> },
      { path: '/report', element: <Report /> },
      { path: '/investigate/signin', element: <InvestigateSignIn /> },
    ],
  },
])
